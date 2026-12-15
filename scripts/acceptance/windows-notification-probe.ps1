param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$WinApp,
    [Alias('VisualDiagnosticOnly')][switch]$BannerOnly
)

# Run in Windows PowerShell 5.1 on the interactive desktop.
$ErrorActionPreference = 'Stop'
$probeDirectory = $PSScriptRoot
$WinApp = (Resolve-Path -LiteralPath $WinApp).Path
$exe = (Resolve-Path -LiteralPath (Join-Path $PackageDir 'win-unpacked/Shortcut Expert.exe')).Path
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace ShortcutExpert -Name ProbeWindow -ReferencedAssemblies System.Windows.Forms -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern System.IntPtr GetForegroundWindow();
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool SetForegroundWindow(System.IntPtr window);
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint process);
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool AttachThreadInput(uint caller, uint target, bool attach);
[System.Runtime.InteropServices.DllImport("kernel32.dll")]
private static extern uint GetCurrentThreadId();
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern System.IntPtr WindowFromPhysicalPoint(long point);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern System.IntPtr SetThreadDpiAwarenessContext(System.IntPtr context);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool ShowWindow(System.IntPtr window, int command);
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern short GetAsyncKeyState(int key);
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
private struct InputInfo { public uint Size, Tick; }
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool GetLastInputInfo(ref InputInfo info);
public static uint LastInput() {
    var info = new InputInfo { Size = 8 };
    if (!GetLastInputInfo(ref info)) throw new System.InvalidOperationException();
    return info.Tick;
}
public static bool Neutral() {
    foreach (System.Windows.Forms.Keys key in System.Enum.GetValues(typeof(System.Windows.Forms.Keys))) {
        if ((int)key >= 1 && (int)key <= 254 && GetAsyncKeyState((int)key) < 0) return false;
    }
    return true;
}
public static System.IntPtr At(int x, int y) {
    return WindowFromPhysicalPoint(((long)y << 32) | (uint)x);
}
public static uint Owner(System.IntPtr window) {
    uint pid;
    GetWindowThreadProcessId(window, out pid);
    return pid;
}
public static bool Restore(System.IntPtr window) {
    return Neutral() && SetForegroundWindow(window);
}
public static bool Activate(System.IntPtr window) {
    ShowWindow(window, 1);
    SetForegroundWindow(window);
    if (GetForegroundWindow() == window) return true;
    uint process;
    uint target = GetWindowThreadProcessId(GetForegroundWindow(), out process);
    uint caller = GetCurrentThreadId();
    if (target == 0 || target == caller || !AttachThreadInput(caller, target, true)) return false;
    try { SetForegroundWindow(window); return GetForegroundWindow() == window; }
    finally { AttachThreadInput(caller, target, false); }
}
'@
$null = [ShortcutExpert.ProbeWindow]::SetThreadDpiAwarenessContext([IntPtr](-4))
$null = [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
$nonce = [Guid]::NewGuid().ToString('N')
$id = "local.shortcut-expert-e2e.$nonce"
$marker = "Shortcut Expert E2E $nonce"
$key = "HKCU:\Software\Classes\AppUserModelId\$id"
$workRoot = Join-Path (Resolve-Path .).Path '.tools/validation/windows-e2e'
$work = Join-Path $workRoot "notice-$nonce"
$data = Join-Path $work 'data'
. (Join-Path $probeDirectory 'windows-notification-text.ps1')
. (Join-Path $probeDirectory 'windows-notification-banner.ps1')
$up = $noticeText.W03.Title
$down = $noticeText.W04.Title
$upBody = $noticeText.W03.Body
$downBody = $noticeText.W04.Body
$result = [ordered]@{
    fixtureCommitted = $false; requested = 0; apiReturned = 0; electronShow = 0; failed = 0
    foregroundRestored = $false
    banner = @(); centerWinApp = @(); centerGroup = $null; history = @(); errors = @(); cleanup = $false
}
$child = $null
$initialInput = [ShortcutExpert.ProbeWindow]::LastInput()
$previousWindow = [ShortcutExpert.ProbeWindow]::GetForegroundWindow()
$previousOwner = [ShortcutExpert.ProbeWindow]::Owner($previousWindow)
$centerWindow = 0
$centerConfirmed = $false
$centerClosed = $false
$centerInputSent = $false
$workCreated = $false
$profileRemoved = $false
$anchor = $null
$keyCreated = $false
$previousData = $env:COACH_TEST_DATA_DIR
$previousId = $env:COACH_E2E_NOTIFICATION_ID
$previousTelemetry = $env:WINAPP_CLI_TELEMETRY_OPTOUT
$previousEncoding = [Console]::OutputEncoding
$stage = 'notification-registration-failed'

function Confirm-ProbeDesktop {
    if ($BannerOnly) { return }
    if ($previousOwner -eq 0 -or ![ShortcutExpert.ProbeWindow]::Neutral()) { throw 'desktop-unconfirmed' }
    $ownerName = (Get-Process -Id $previousOwner).ProcessName
    if ($ownerName -in 'ShellExperienceHost','ShellHost','SearchHost','StartMenuExperienceHost') {
        throw 'preexisting-shell-surface'
    }
}

function Assert-InitialForeground {
    if (![ShortcutExpert.ProbeWindow]::Neutral()) { throw 'keys-held' }
    if ([ShortcutExpert.ProbeWindow]::LastInput() -ne $initialInput) { throw 'input-changed' }
    if ([ShortcutExpert.ProbeWindow]::GetForegroundWindow() -ne $previousWindow) { throw 'foreground-changed' }
    if ([ShortcutExpert.ProbeWindow]::Owner($previousWindow) -ne $previousOwner) { throw 'owner-changed' }
}

function Find-TestNotificationGroup($element) {
    if (Test-NoticeElement $element Group ListViewHeaderItem) {
        if (Test-NoticeSender @(Get-VisibleText $element) 'Title' $nonce) { $element; return }
    }
    foreach ($childElement in $element.children) { Find-TestNotificationGroup $childElement }
}

function Read-CenterGrid([long]$window, [string]$grid) {
    try {
        $response = Invoke-ProbeCommand $WinApp "ui inspect $grid -w $window --depth 15 --json"
        if ($response.ExitCode -ne 0) { return }
        $tree = $response.Output | ConvertFrom-Json
        $tree.windows.elements | Where-Object automationId -ceq $grid
    } catch { }
}

function Invoke-CenterWorker([long]$window, [ValidateSet('verify','expand')][string]$action) {
    # Bind the action to the verified UIA object. CLI selectors can resolve again after the tree changes.
    $directory = $probeDirectory
    if (!$directory) { $directory = 'scripts/acceptance' }
    $worker = Get-Content -LiteralPath (Join-Path $directory 'windows-notification-group.ps1') -Raw
    $script = "& {`n$worker`n} $window '$nonce' '$action'"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
    $shell = Join-Path $PSHOME 'powershell.exe'
    (Invoke-ProbeCommand $shell "-NoProfile -NonInteractive -STA -EncodedCommand $encoded").ExitCode -eq 0
}

function Confirm-CenterWindow([long]$window, $roots) {
    if ($roots.Count -eq 1) { return $true }
    return [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -eq $window -and
        (Invoke-CenterWorker $window verify)
}

function Get-VisibleCenterNotices($root, [long]$window, [string]$grid) {
    $group = @(Find-TestNotificationGroup $root)
    if ($group.Count -ne 1) {
        $result.centerGroup = 'test-group-unconfirmed'
        return
    }
    $visible = @(Get-CenterEvidence $group[0] $nonce $noticeText | Sort-Object -Unique)
    if ($visible.Count -eq 2) { return $visible }
    if (!(Test-CenterActive $window) -or !(Invoke-CenterWorker $window expand)) {
        $result.centerGroup = 'expansion-unconfirmed'
        return $visible
    }
    $after = @(Wait-ExpandedNotices $window $grid)
    $result.centerGroup = if ($after.Count -eq 2) { 'expanded-visible' } else { 'expanded-visibility-unconfirmed' }
    if ($after.Count) { return $after }
    return $visible
}

function Wait-ExpandedNotices([long]$window, [string]$grid) {
    $after = @(Read-ExpandedNotices $window $grid)
    if ($after.Count -eq 2) { return $after }
    # The group can report Expanded before its notification rows become visible to UIA.
    Start-Sleep -Milliseconds 250
    $retry = @(Read-ExpandedNotices $window $grid)
    if ($retry.Count) { return $retry }
    return $after
}

function Read-ExpandedNotices([long]$window, [string]$grid) {
    $expanded = @(Read-CenterGrid $window $grid)
    if ($expanded.Count -ne 1) { return }
    $confirmed = @(Find-TestNotificationGroup $expanded[0])
    if ($confirmed.Count -ne 1 -or $confirmed[0].expandState -ne 'Expanded') { return }
    Get-CenterEvidence $confirmed[0] $nonce $noticeText | Sort-Object -Unique
}

function Wait-CenterGrid([long]$window, [string]$grid) {
    try {
        $response = Invoke-ProbeCommand $WinApp "ui wait-for $grid -w $window --timeout 1000 --json"
        if ($response.ExitCode -ne 0) { return $false }
        $wait = $response.Output | ConvertFrom-Json
        return $wait.found -eq $true
    } catch { return $false }
}

function Invoke-ProbeCommand([string]$executable, [string]$arguments) {
    # Windows PowerShell can lose the process handle returned by Start-Process -PassThru.
    $start = [Diagnostics.ProcessStartInfo]::new($executable, $arguments)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(5000)) {
            $process.Kill()
            [void]$process.WaitForExit(1000)
            return
        }
        if (!$output.Wait(500)) { return }
        [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $output.Result }
    } finally { $process.Dispose() }
}

function Send-CenterChord([long]$window) {
    if (![ShortcutExpert.ProbeWindow]::Neutral() -or
        [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -ne $window) { return $false }
    (Invoke-ProbeCommand $WinApp "ui send-keys win+n --via send-input --allow-system-keys -w $window --json").ExitCode -eq 0
}

function Open-ProbeCenter([long]$window) {
    if (!(Send-CenterChord $window)) { throw 'center-open-input-failed' }
    return [ShortcutExpert.ProbeWindow]::LastInput()
}

function Get-ShellForeground($shell) {
    $foreground = [ShortcutExpert.ProbeWindow]::GetForegroundWindow()
    if ($foreground -eq [IntPtr]::Zero) { return }
    try {
        $owner = [System.Windows.Automation.AutomationElement]::FromHandle($foreground).Current.ProcessId
        if ($owner -in $shell) { $foreground.ToInt64() }
    } catch [System.Windows.Automation.ElementNotAvailableException] { }
}

function Wait-CenterWindow {
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost,explorer -ErrorAction SilentlyContinue | ForEach-Object Id)
    $deadline = Get-NoticeDeadline 4
    $candidate = 0
    do {
        $current = Get-ShellForeground $shell
        if ($current) { $candidate = $current }
        Start-Sleep -Milliseconds 200
    } until ([Diagnostics.Stopwatch]::GetTimestamp() -ge $deadline)
    return $candidate
}

function Test-CenterActive([long]$window) {
    return [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -eq $window -and
        [ShortcutExpert.ProbeWindow]::LastInput() -eq $centerInput -and [ShortcutExpert.ProbeWindow]::Neutral()
}

function Close-ProbeCenter {
    if (!$centerInputSent) { return $true }
    if (!$centerConfirmed) { return $false }
    if ([ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -ne $centerWindow) { return $true }
    if (!(Test-CenterActive $centerWindow)) { return $false }
    if (!(Send-CenterChord $centerWindow)) { throw 'center-close-input-failed' }
    Start-Sleep -Milliseconds 250
    return [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -ne $centerWindow
}

function Restore-NotificationForeground {
    if (!$anchor) { return $true }
    if ($previousOwner -eq 0 -or [ShortcutExpert.ProbeWindow]::Owner($previousWindow) -ne $previousOwner) { return $false }
    $current = [ShortcutExpert.ProbeWindow]::GetForegroundWindow()
    if ($current -eq $previousWindow) { return $true }
    if ($current -ne $anchor.Handle -or !$centerClosed) { return $false }
    if (![ShortcutExpert.ProbeWindow]::Neutral()) { return $false }
    [void][ShortcutExpert.ProbeWindow]::Restore($previousWindow)
    Wait-NotificationForeground
}

function Wait-NotificationForeground {
    $limit = Get-NoticeDeadline 1
    do {
        [System.Windows.Forms.Application]::DoEvents()
        if ([ShortcutExpert.ProbeWindow]::GetForegroundWindow() -eq $previousWindow) {
            return [ShortcutExpert.ProbeWindow]::Owner($previousWindow) -eq $previousOwner
        }
        Start-Sleep -Milliseconds 30
    } until ([Diagnostics.Stopwatch]::GetTimestamp() -ge $limit)
    return $false
}

function Remove-ProbeProfile {
    if (!$workCreated) { return $true }
    if ($child -and !$child.HasExited) { return $false }
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    $parent = (Resolve-Path -LiteralPath $workRoot).ProviderPath
    if ($resolved -ine [IO.Path]::Combine($parent, "notice-$nonce")) { return $false }
    $directory = Get-Item -LiteralPath $resolved
    while ($directory) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        $directory = $directory.Parent
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
    return !(Test-Path -LiteralPath $resolved)
}

function Get-NotificationProbeStatus {
    if ($BannerOnly) { return 2 }
    $observed = [ordered]@{
        fixture = $result.fixtureCommitted
        cleanup = $result.cleanup
        requested = $result.requested
        returned = $result.apiReturned
        failed = $result.failed
        errors = $result.errors.Count
        banners = $result.banner.Count
        centerOperations = @($result.centerWinApp | Sort-Object -Unique).Count
        historyMaximize = @($result.history | Where-Object { $_ -eq 'W03' }).Count
        historyRestore = @($result.history | Where-Object { $_ -eq 'W04' }).Count
    }
    $expected = @{
        fixture = $true
        cleanup = $true
        requested = 3
        returned = 3
        failed = 0
        errors = 0
        banners = 2
        centerOperations = 2
        historyMaximize = 2
        historyRestore = 1
    }
    foreach ($check in $observed.Keys) {
        if ($observed[$check] -ne $expected[$check]) { return 1 }
    }
    return 0
}

function Get-NoticeDeadline([int]$seconds) {
    [Diagnostics.Stopwatch]::GetTimestamp() + $seconds * [Diagnostics.Stopwatch]::Frequency
}

function Read-NotificationDelivery([string]$log) {
    $delivery = @(Get-Content -LiteralPath $log | Where-Object { $_.StartsWith('V01_DELIVERY ') } |
        ForEach-Object { $_.Substring(13) | ConvertFrom-Json })
    $result.requested = @($delivery | Where-Object status -eq 'requested').Count
    $result.apiReturned = @($delivery | Where-Object status -eq 'api-returned').Count
    $result.electronShow = @($delivery | Where-Object status -eq 'show-event').Count
    $result.failed = @($delivery | Where-Object status -eq 'failed').Count
}

function Get-ProbeHistory {
    $history = [Windows.UI.Notifications.ToastNotificationManager]::History.GetHistory($id)
    foreach ($entry in $history) {
        $text = @($entry.Content.GetElementsByTagName('text') | ForEach-Object InnerText)
        if ($up -cin $text -and $upBody -cin $text) { 'W03' }
        if ($down -cin $text -and $downBody -cin $text) { 'W04' }
    }
}

function Watch-NotificationFixture($process, [string]$log, [long]$deadline) {
    $committed = $false
    do {
        $result.banner = @(($result.banner + @(Find-VisibleBanners)) | Sort-Object -Unique)
        if (!$committed -and (Select-String -LiteralPath $log -SimpleMatch 'V01_FIXTURE_COMMITTED ')) {
            $committed = $true
        }
        if ($committed -and $result.banner.Count -eq 2) { break }
        Start-Sleep -Milliseconds 250
    } until ([Diagnostics.Stopwatch]::GetTimestamp() -ge $deadline -or $process.HasExited)
    return $committed
}

function Read-ProbeCenter([long]$window, $roots, $gridReady) {
    if (!(Test-CenterActive $window)) { throw 'center-interrupted' }
    if (!$gridReady) { $result.errors += 'center-wait-unconfirmed' }
    if (!$centerConfirmed) { $result.errors += 'center-surface-unconfirmed' }
    if ($roots.Count -eq 1 -and $gridReady) {
        $result.centerWinApp = @(Get-VisibleCenterNotices $roots[0] $window 'NotificationCenterGrid')
    }
}

function Stop-NotificationProbe {
    if (!$child) { return }
    if (!$child.WaitForExit(45000)) {
        $result.errors += 'probe-process-timeout'
        $child.Kill()
        $child.WaitForExit()
    }
    if ($child.ExitCode -ne 0) { $result.errors += 'probe-process-error' }
}

function Clear-ProbeProfile {
    try {
        if (Remove-ProbeProfile) { return $true }
        $result.errors += 'probe-profile-cleanup-unconfirmed'
    } catch { $result.errors += 'probe-profile-cleanup-failed' }
    return $false
}

function Remove-ProbeRegistration {
    if (!$keyCreated) { return $true }
    $cleared = $false
    try {
        [Windows.UI.Notifications.ToastNotificationManager]::History.Clear($id)
        $remaining = @([Windows.UI.Notifications.ToastNotificationManager]::History.GetHistory($id) | ForEach-Object { $_ })
        $cleared = $remaining.Count -eq 0
    } catch { $result.errors += 'history-cleanup-unconfirmed' }
    try { Remove-Item -LiteralPath $key -ErrorAction Stop }
    catch { $result.errors += 'registration-cleanup-failed' }
    return $cleared -and !(Test-Path -LiteralPath $key)
}

function Show-ProbeAnchor($form) {
    $form.Text = 'Shortcut Expert notification probe'
    $form.ShowInTaskbar = $false
    $form.Show()
    [System.Windows.Forms.Application]::DoEvents()
    if (![ShortcutExpert.ProbeWindow]::Activate($form.Handle)) { throw 'fixture-foreground-unconfirmed' }
    if ([ShortcutExpert.ProbeWindow]::LastInput() -ne $initialInput) { throw 'input-changed' }
}

function Restore-ProbeCenter {
    try {
        if (Close-ProbeCenter) { return $true }
        $result.errors += 'center-close-unconfirmed'
    } catch { $result.errors += 'center-close-failed' }
    return $false
}

function Restore-ProbeFocus {
    try {
        $result.foregroundRestored = Restore-NotificationForeground
        if (!$result.foregroundRestored) { $result.errors += 'foreground-restore-unconfirmed' }
    } catch { $result.errors += 'fixture-window-cleanup-failed' }
    finally { if ($anchor) { $anchor.Dispose() } }
}

function Assert-FreshProbe {
    if (Test-Path -LiteralPath $key) { throw 'notification-id-already-exists' }
    if (Test-Path -LiteralPath $work) { throw 'probe-directory-already-exists' }
}

function Test-ProbeCleanup {
    return $result.foregroundRestored -and $profileRemoved -and $centerClosed -and $registrationRemoved
}

function Invoke-NotificationProbe {
    try {
        $stage = 'notification-desktop-unavailable'
        Confirm-ProbeDesktop
        $stage = 'notification-registration-failed'
        Assert-FreshProbe
        New-Item -Path $key -Force | Out-Null
        $keyCreated = $true
        New-ItemProperty -LiteralPath $key -Name DisplayName -Value $marker -Type String | Out-Null
        New-Item -ItemType Directory -Path $data -Force | Out-Null
        $workCreated = $true
        $env:COACH_TEST_DATA_DIR = $data
        $env:COACH_E2E_NOTIFICATION_ID = $id
        $env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $observationDeadline = Get-NoticeDeadline 30
        $log = Join-Path $work 'stdout.txt'
        $stage = 'notification-fixture-observation-failed'
        $child = Start-Process -FilePath $exe -ArgumentList '--os-notification-acceptance','--isolated-notification-probe' `
            -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
        $null = $child.Handle
        $result.fixtureCommitted = Watch-NotificationFixture $child $log $observationDeadline
        Read-NotificationDelivery $log
        try { $result.history = @(Get-ProbeHistory) }
        catch { $result.errors += 'history-unavailable' }
        if (!$BannerOnly) {
            $stage = 'notification-center-open-failed'
            Assert-InitialForeground
            $anchor = [System.Windows.Forms.Form]::new()
            $stage = 'notification-anchor-foreground-unconfirmed'
            Show-ProbeAnchor $anchor
            $stage = 'notification-center-input-failed'
            $centerInputSent = $true
            $centerInput = Open-ProbeCenter ($anchor.Handle.ToInt64())
            $stage = 'notification-center-inspection-failed'
            $candidateCenter = Wait-CenterWindow
            if ($candidateCenter) {
                $grid = 'NotificationCenterGrid'
                $gridReady = Wait-CenterGrid $candidateCenter $grid
                # Identify the center for cleanup even when the display wait failed.
                $roots = @(Read-CenterGrid $candidateCenter $grid)
                $centerWindow = $candidateCenter
                $centerConfirmed = Confirm-CenterWindow $candidateCenter $roots
                Read-ProbeCenter $candidateCenter $roots $gridReady
            }
        }
    } catch {
        $result.errors += $stage
    } finally {
        $centerClosed = Restore-ProbeCenter
        Restore-ProbeFocus
        try { Stop-NotificationProbe }
        catch { $result.errors += 'probe-process-cleanup-failed' }
        $profileRemoved = Clear-ProbeProfile
        $registrationRemoved = Remove-ProbeRegistration
        $env:COACH_TEST_DATA_DIR = $previousData
        $env:COACH_E2E_NOTIFICATION_ID = $previousId
        $env:WINAPP_CLI_TELEMETRY_OPTOUT = $previousTelemetry
        [Console]::OutputEncoding = $previousEncoding
        $result.cleanup = Test-ProbeCleanup
        $result | ConvertTo-Json -Compress
    }
}

Invoke-NotificationProbe
exit (Get-NotificationProbeStatus)
