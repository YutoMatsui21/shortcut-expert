param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$WinApp
)

# Run in Windows PowerShell 5.1 on the interactive desktop.
$ErrorActionPreference = 'Stop'
$WinApp = (Resolve-Path -LiteralPath $WinApp).Path
$exe = (Resolve-Path -LiteralPath (Join-Path $PackageDir 'win-unpacked/Shortcut Expert.exe')).Path
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace ShortcutExpert -Name ProbeWindow -MemberDefinition @'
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
public static bool Activate(System.IntPtr window) {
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
$null = [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
$nonce = [Guid]::NewGuid().ToString('N')
$id = "local.shortcut-expert-e2e.$nonce"
$marker = "Shortcut Expert E2E $nonce"
$key = "HKCU:\Software\Classes\AppUserModelId\$id"
$workRoot = Join-Path (Resolve-Path .).Path '.tools/validation/windows-e2e'
$work = Join-Path $workRoot "notice-$nonce"
$data = Join-Path $work 'data'
$up = 'Win + ' + [char]0x2191 + " $nonce"
$down = 'Win + ' + [char]0x2193 + " $nonce"
$upBody = -join [char[]](0x30a6,0x30a3,0x30f3,0x30c9,0x30a6,0x3092,0x6700,0x5927,0x5316,0x3059,0x308b)
$downBody = -join [char[]](0x6700,0x5927,0x5316,0x89e3,0x9664,0x30fb,0x6700,0x5c0f,0x5316)
$result = [ordered]@{
    fixtureCommitted = $false; requested = 0; apiReturned = 0; electronShow = 0; failed = 0
    banner = @(); center = @(); centerWinApp = @(); history = @(); errors = @(); cleanup = $false
}
$child = $null
$centerWindow = 0
$centerConfirmed = $false
$centerClosed = $false
$centerInputSent = $false
$workCreated = $false
$profileRemoved = $false
$anchor = $null
$keyCreated = $false
$historyCleared = $false
$previousData = $env:COACH_TEST_DATA_DIR
$previousId = $env:COACH_E2E_NOTIFICATION_ID
$previousTelemetry = $env:WINAPP_CLI_TELEMETRY_OPTOUT
$previousEncoding = [Console]::OutputEncoding
$stage = 'notification-registration-failed'

function Get-VisibleText($root) {
    foreach ($element in $root.FindAll([System.Windows.Automation.TreeScope]::Subtree,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        $state = $element.Current
        if (!$state.IsOffscreen -and $state.BoundingRectangle.Width -gt 0 -and $state.BoundingRectangle.Height -gt 0) {
            $state.Name
        }
    }
}

function Contains-Text($texts, [string]$value) {
    foreach ($entry in $texts) {
        if ($entry -and $entry.Contains($value)) { return $true }
    }
    return $false
}

function Find-ToastSurface([switch]$Banner) {
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost,explorer -ErrorAction SilentlyContinue | ForEach-Object Id)
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $root.FindAll([System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            $state = $window.Current
            if ($state.ProcessId -notin $shell -or $state.IsOffscreen -or $state.NativeWindowHandle -eq 0) { continue }
            if ($Banner -and ($state.HasKeyboardFocus -or ($state.AutomationId -notmatch '^(ToastPopup|ToastWindow)$' -and $state.ClassName -notmatch '^(ToastWnd|ToastWindow)$'))) { continue }
            $texts = @(Get-VisibleText $window)
            $matchesUp = (Contains-Text $texts $up) -and (Contains-Text $texts $upBody)
            $matchesDown = (Contains-Text $texts $down) -and (Contains-Text $texts $downBody)
            if ($matchesUp -or $matchesDown) {
                [pscustomobject]@{ window = $state.NativeWindowHandle; up = $matchesUp; down = $matchesDown }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
}

function Get-NoticeMatches($surface) {
    if ($surface.up) { 'W03' }
    if ($surface.down) { 'W04' }
}

function Find-WinAppText($element, [string]$name) {
    if ($element.isOffscreen -eq $false -and $element.width -gt 0 -and $element.height -gt 0 -and $element.name -and $element.name.Contains($name)) { return $true }
    foreach ($childElement in $element.children) {
        if (Find-WinAppText $childElement $name) { return $true }
    }
    return $false
}

function Test-CenterTree($element) {
    if ($element.automationId -ceq 'NotificationCenterGrid') { return $true }
    foreach ($childElement in $element.children) {
        if (Test-CenterTree $childElement) { return $true }
    }
    return $false
}

function Remove-ProbeProfile {
    if (!$workCreated) { return $true }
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

try {
    if (Test-Path -LiteralPath $key) { throw 'notification-id-already-exists' }
    if (Test-Path -LiteralPath $work) { throw 'probe-directory-already-exists' }
    New-Item -Path $key -Force | Out-Null
    $keyCreated = $true
    New-ItemProperty -LiteralPath $key -Name DisplayName -Value $marker -Type String | Out-Null
    New-Item -ItemType Directory -Path $data -Force | Out-Null
    $workCreated = $true
    $env:COACH_TEST_DATA_DIR = $data
    $env:COACH_E2E_NOTIFICATION_ID = $id
    $env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $log = Join-Path $work 'stdout.txt'
    $stage = 'notification-fixture-observation-failed'
    $child = Start-Process -FilePath $exe -ArgumentList '--os-notification-acceptance','--isolated-notification-probe' `
        -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    $committed = $null
    do {
        foreach ($surface in @(Find-ToastSurface -Banner)) { $result.banner += @(Get-NoticeMatches $surface) }
        if (!$committed -and (Select-String -LiteralPath $log -SimpleMatch 'V01_FIXTURE_COMMITTED ')) {
            $committed = [DateTime]::UtcNow
        }
        Start-Sleep -Milliseconds 250
    } until (($committed -and [DateTime]::UtcNow -ge $committed.AddSeconds(2)) -or [DateTime]::UtcNow -ge $deadline -or $child.HasExited)
    $result.banner = @($result.banner | Sort-Object -Unique)
    $delivery = @(Get-Content -LiteralPath $log | Where-Object { $_.StartsWith('V01_DELIVERY ') } |
        ForEach-Object { $_.Substring(13) | ConvertFrom-Json })
    $result.fixtureCommitted = [bool]$committed
    $result.requested = @($delivery | Where-Object status -eq 'requested').Count
    $result.apiReturned = @($delivery | Where-Object status -eq 'api-returned').Count
    $result.electronShow = @($delivery | Where-Object status -eq 'show-event').Count
    $result.failed = @($delivery | Where-Object status -eq 'failed').Count
    try {
        $history = [Windows.UI.Notifications.ToastNotificationManager]::History.GetHistory($id)
        foreach ($entry in $history) {
            $text = @($entry.Content.GetElementsByTagName('text') | ForEach-Object InnerText)
            if ($up -cin $text -and $upBody -cin $text) { $result.history += 'W03' }
            if ($down -cin $text -and $downBody -cin $text) { $result.history += 'W04' }
        }
    } catch { $result.errors += 'history-unavailable' }
    $stage = 'notification-center-open-failed'
    $anchor = [System.Windows.Forms.Form]::new()
    $anchor.Text = 'Shortcut Expert notification probe'
    $anchor.ShowInTaskbar = $false
    $anchor.Show()
    [System.Windows.Forms.Application]::DoEvents()
    if (![ShortcutExpert.ProbeWindow]::Activate($anchor.Handle)) { throw 'fixture-foreground-unconfirmed' }
    $centerInputSent = $true
    $null = & $WinApp ui send-keys win+n --via send-input --allow-system-keys -w $anchor.Handle.ToInt64() --json
    if ($LASTEXITCODE -ne 0) { throw 'center-open-input-failed' }
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost,explorer -ErrorAction SilentlyContinue | ForEach-Object Id)
    $deadline = [DateTime]::UtcNow.AddSeconds(4)
    $candidateCenter = 0
    $stage = 'notification-center-inspection-failed'
    do {
        $foreground = [ShortcutExpert.ProbeWindow]::GetForegroundWindow()
        if ($foreground -ne [IntPtr]::Zero) {
            try {
                $owner = [System.Windows.Automation.AutomationElement]::FromHandle($foreground).Current.ProcessId
                if ($owner -in $shell) { $candidateCenter = $foreground.ToInt64() }
            } catch [System.Windows.Automation.ElementNotAvailableException] { }
        }
        $surface = Find-ToastSurface | Where-Object { $_.window -eq $candidateCenter } | Select-Object -First 1
        if ($surface) { break }
        Start-Sleep -Milliseconds 200
    } until ([DateTime]::UtcNow -ge $deadline)
    if ($candidateCenter) {
        $tree = & $WinApp ui inspect -w $candidateCenter --depth 15 --json | ConvertFrom-Json
        foreach ($root in $tree.windows.elements) {
            if (!(Test-CenterTree $root)) { continue }
            $centerWindow = $candidateCenter
            $centerConfirmed = $true
            if ($surface) { $result.center = @(Get-NoticeMatches $surface) }
            if ((Find-WinAppText $root $up) -and (Find-WinAppText $root $upBody)) { $result.centerWinApp += 'W03' }
            if ((Find-WinAppText $root $down) -and (Find-WinAppText $root $downBody)) { $result.centerWinApp += 'W04' }
        }
        if (!$centerConfirmed) { $result.errors += 'center-surface-unconfirmed' }
    }
} catch {
    $result.errors += $stage
} finally {
    try {
        if ($centerConfirmed -and [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -eq $centerWindow) {
            $null = & $WinApp ui send-keys win+n --via send-input --allow-system-keys -w $centerWindow --json
            Start-Sleep -Milliseconds 250
        }
        $centerClosed = !$centerInputSent -or ($centerConfirmed -and [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -ne $centerWindow)
        if (!$centerClosed) { $result.errors += 'center-close-unconfirmed' }
    } catch { $result.errors += 'center-close-failed' }
    try { if ($anchor) { $anchor.Dispose() } }
    catch { $result.errors += 'fixture-window-cleanup-failed' }
    try {
        if ($child -and !$child.WaitForExit(45000)) { $child.Kill(); $child.WaitForExit() }
    } catch { $result.errors += 'probe-process-cleanup-failed' }
    try {
        $profileRemoved = (!$child -or $child.HasExited) -and (Remove-ProbeProfile)
        if (!$profileRemoved) { $result.errors += 'probe-profile-cleanup-unconfirmed' }
    } catch { $result.errors += 'probe-profile-cleanup-failed' }
    if ($keyCreated) {
        try {
            [Windows.UI.Notifications.ToastNotificationManager]::History.Clear($id)
            $remaining = @([Windows.UI.Notifications.ToastNotificationManager]::History.GetHistory($id) | ForEach-Object { $_ })
            $historyCleared = $remaining.Count -eq 0
        } catch { $result.errors += 'history-cleanup-unconfirmed' }
        try { Remove-Item -LiteralPath $key -ErrorAction Stop }
        catch { $result.errors += 'registration-cleanup-failed' }
    }
    $env:COACH_TEST_DATA_DIR = $previousData
    $env:COACH_E2E_NOTIFICATION_ID = $previousId
    $env:WINAPP_CLI_TELEMETRY_OPTOUT = $previousTelemetry
    [Console]::OutputEncoding = $previousEncoding
    $result.cleanup = $profileRemoved -and $centerClosed -and (!$keyCreated -or ($historyCleared -and !(Test-Path -LiteralPath $key)))
    $result | ConvertTo-Json -Compress
}
$centerMatches = @($result.center + $result.centerWinApp | Sort-Object -Unique)
if (!$result.fixtureCommitted -or $result.requested -ne 3 -or $result.apiReturned -ne 3 -or
    $result.failed -ne 0 -or $centerMatches.Count -ne 2 -or $result.banner.Count -ne 2 -or
    @($result.history | Where-Object { $_ -eq 'W03' }).Count -ne 2 -or
    @($result.history | Where-Object { $_ -eq 'W04' }).Count -ne 1 -or
    $result.errors.Count -ne 0 -or !$result.cleanup) { exit 1 }
