param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$WinApp,
    [switch]$ObserveBannerVisually,
    [switch]$PacedVisualDiagnostic,
    [switch]$VisualDiagnosticOnly
)

# Run in Windows PowerShell 5.1 on the interactive desktop.
$ErrorActionPreference = 'Stop'
if ($VisualDiagnosticOnly) {
    if ($PSBoundParameters.ContainsKey('ObserveBannerVisually') -and !$ObserveBannerVisually) {
        throw 'conflicting-visual-observation-options'
    }
    $ObserveBannerVisually = $true
}
if ($PacedVisualDiagnostic -and !$ObserveBannerVisually) { throw 'paced-diagnostic-requires-visual-observation' }
$probeDirectory = $PSScriptRoot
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
. (Join-Path $probeDirectory 'windows-notification-text.ps1')
$up = $noticeText.W03.Title + " $nonce"
$down = $noticeText.W04.Title + " $nonce"
$upBody = $noticeText.W03.Body
$downBody = $noticeText.W04.Body
$result = [ordered]@{
    fixtureCommitted = $false; requested = 0; apiReturned = 0; electronShow = 0; failed = 0
    banner = @(); centerWinApp = @(); centerGroup = $null; history = @(); errors = @(); cleanup = $false
    visualMarkerObserved = $null; visualFrames = 0; visualError = $null
    visualTitleOperations = @(); visualBannerOperations = @()
    pacedVisualDiagnostic = [bool]$PacedVisualDiagnostic; pacedCadenceConfirmed = $null
    visualJapaneseOcr = $null
}
$child = $null
$visualChild = $null
$visualLog = Join-Path $work 'visual.txt'
$finalSweepSignal = Join-Path $work 'final-sweep'
$previousVisualBanners = $env:COACH_E2E_VISUAL_BANNERS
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
        if (Test-VisibleBounds $state.IsOffscreen $state.BoundingRectangle.Width $state.BoundingRectangle.Height) {
            $state.Name
        }
    }
}

function Test-VisibleBounds($offscreen, $width, $height) {
    if ($offscreen -ne $false) { return $false }
    if ($width -le 0) { return $false }
    return $height -gt 0
}

function Contains-Text($texts, [string]$value) {
    foreach ($entry in $texts) {
        if ($entry -and $entry.Contains($value)) { return $true }
    }
    return $false
}

function Test-BannerWindow($state, $shell) {
    if ($state.ProcessId -notin $shell) { return $false }
    if ($state.IsOffscreen) { return $false }
    if ($state.HasKeyboardFocus) { return $false }
    if ($state.AutomationId -match '^(ToastPopup|ToastWindow)$') { return $true }
    return $state.ClassName -match '^(ToastWnd|ToastWindow)$'
}

function Find-VisibleBanners {
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost,explorer -ErrorAction SilentlyContinue | ForEach-Object Id)
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $root.FindAll([System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if (Test-BannerWindow $window.Current $shell) {
                Get-NoticeMatches @(Get-VisibleText $window)
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] { }
    }
}

function Get-NoticeMatches($texts) {
    if ((Contains-Text $texts $up) -and (Contains-Text $texts $upBody)) { 'W03' }
    if ((Contains-Text $texts $down) -and (Contains-Text $texts $downBody)) { 'W04' }
}

function Get-WinAppVisibleText($element) {
    if (Test-VisibleBounds $element.isOffscreen $element.width $element.height) { $element.name }
    foreach ($childElement in $element.children) {
        Get-WinAppVisibleText $childElement
    }
}

function Find-TestNotificationGroup($element) {
    $isHeader = $element.type -ceq 'Group' -and $element.className -ceq 'ListViewHeaderItem'
    if ($isHeader -and $element.isOffscreen -eq $false) {
        $header = @($element.children | Where-Object {
            $_.type -ceq 'Text' -and $_.automationId -ceq 'Title' -and $_.name -ceq $marker
        })
        if ($header.Count -eq 1) { $element; return }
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
    $visible = @(Get-NoticeMatches @(Get-WinAppVisibleText $root))
    if ($visible.Count -eq 2) { return $visible }
    if (@(Find-TestNotificationGroup $root).Count -ne 1) {
        $result.centerGroup = 'test-group-unconfirmed'
        return $visible
    }
    if ([ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -ne $window -or
        !(Invoke-CenterWorker $window expand)) {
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
    Get-NoticeMatches @(Get-WinAppVisibleText $confirmed[0])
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
    (Invoke-ProbeCommand $WinApp "ui send-keys win+n --via send-input --allow-system-keys -w $window --json").ExitCode -eq 0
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

function Stop-VisualObservation($process) {
    if (!$process) { return }
    # End capture before the center opens, so a notification seen there cannot supply evidence.
    $status = 0
    if ($process.HasExited) {
        $status = $process.ExitCode
    } else {
        try { $process.Kill() }
        catch {
            if (!$process.HasExited) { throw }
            $status = $process.ExitCode
        }
    }
    if (!$process.WaitForExit(1000)) { throw 'visual-observer-stop-unconfirmed' }
    $process.Dispose()
    return $status
}

function Complete-VisualObservation($process, $fixture, [bool]$fixtureCommitted) {
    if (!$process) { return }
    # Request a complete display sweep after the final notification and before opening the center.
    if ($VisualDiagnosticOnly) {
        # The worker stops starting captures at the shared deadline. Allow an in-flight OCR to return.
        if (!$fixtureCommitted -or $fixture.HasExited) { New-Item -ItemType File -Path $finalSweepSignal | Out-Null }
        $null = $process.WaitForExit(4500)
    } elseif ($fixtureCommitted) {
        New-Item -ItemType File -Path $finalSweepSignal | Out-Null
        $null = $process.WaitForExit(8000)
    }
    $exit = Stop-VisualObservation $process
    $readings = @(Get-Content -LiteralPath $visualLog -ErrorAction SilentlyContinue)
    $frames = @($readings |
        Where-Object { $_ -in @('seen', 'not-seen') })
    $result.visualFrames = $frames.Count
    if ($frames.Count -gt 0) { $result.visualMarkerObserved = $frames -contains 'seen' }
    $result.visualError = Get-VisualObservationError $exit $readings $frames.Count
    Read-VisualReport $readings
}

function Get-VisualObservationError($exit, $readings, $frameCount) {
    if ($exit -ne 0) { return 'visual-worker-failed' }
    if ($readings -notcontains 'observation-complete') { return 'visual-observation-incomplete' }
    if ($frameCount -eq 0) { return 'visual-no-frame-result' }
}

function Read-VisualReport($readings) {
    $result.visualBannerOperations = @($readings | Where-Object { $_ -in @('W03', 'W04') } |
        ForEach-Object { $_.ToString() } | Sort-Object -Unique)
    $result.visualTitleOperations = @($readings | Where-Object { $_ -in @('title-W03', 'title-W04') } |
        ForEach-Object { $_.Substring(6) } | Sort-Object -Unique)
    if ($readings -contains 'japanese-ocr-available') { $result.visualJapaneseOcr = $true }
    elseif ($readings -contains 'japanese-ocr-unavailable') { $result.visualJapaneseOcr = $false }
}

function Start-VisualObservation([long]$diagnosticDeadline, $fixture) {
    if (!$ObserveBannerVisually) { return }
    try {
        $visualScript = Join-Path $probeDirectory 'windows-notification-visual.ps1'
        $parentStarted = (Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks
        $arguments = @('-NoProfile', '-NonInteractive', '-File', ('"' + $visualScript + '"'),
            $nonce, $PID, $parentStarted, ('"' + $finalSweepSignal + '"'), $diagnosticDeadline)
        if ($fixture) {
            $arguments += @($fixture.Id, $fixture.StartTime.ToUniversalTime().Ticks)
        }
        $process = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -WindowStyle Hidden -PassThru `
            -ArgumentList $arguments `
            -RedirectStandardOutput $visualLog
        $null = $process.Handle
        $process
    } catch { $result.visualError = 'visual-initialization-failed' }
}

function Get-NotificationProbeStatus {
    if ($PacedVisualDiagnostic -or $VisualDiagnosticOnly) { return 2 }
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

function Watch-NotificationFixture($process, [string]$log, [long]$deadline, [int]$postCommitSeconds) {
    $committed = $false
    do {
        if (!$VisualDiagnosticOnly) { $result.banner += @(Find-VisibleBanners) }
        if (!$committed -and (Select-String -LiteralPath $log -SimpleMatch 'V01_FIXTURE_COMMITTED ')) {
            $committed = $true
            $deadline = [Math]::Min($deadline, (Get-NoticeDeadline $postCommitSeconds))
        }
        Start-Sleep -Milliseconds 250
    } until ([Diagnostics.Stopwatch]::GetTimestamp() -ge $deadline -or $process.HasExited)
    return $committed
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
    $env:COACH_E2E_VISUAL_BANNERS = if ($PacedVisualDiagnostic) { '1' } else { $null }
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $observationSeconds = if ($PacedVisualDiagnostic) { 36 } else { 30 }
    $diagnosticDeadline = if ($VisualDiagnosticOnly) { Get-NoticeDeadline $observationSeconds } else { 0L }
    if (!$VisualDiagnosticOnly) { $visualChild = Start-VisualObservation }
    $log = Join-Path $work 'stdout.txt'
    $stage = 'notification-fixture-observation-failed'
    $child = Start-Process -FilePath $exe -ArgumentList '--os-notification-acceptance','--isolated-notification-probe' `
        -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
    if ($VisualDiagnosticOnly) { $visualChild = Start-VisualObservation $diagnosticDeadline $child }
    $observationDeadline = if ($diagnosticDeadline) { $diagnosticDeadline } else {
        Get-NoticeDeadline $observationSeconds
    }
    $postCommitSeconds = if ($VisualDiagnosticOnly) { $observationSeconds } else { 2 }
    $committed = Watch-NotificationFixture $child $log $observationDeadline $postCommitSeconds
    $stage = 'visual-observer-stop-unconfirmed'
    Complete-VisualObservation $visualChild $child $committed
    $visualChild = $null
    $stage = 'notification-fixture-observation-failed'
    $result.banner = @($result.banner | Sort-Object -Unique)
    if ($PacedVisualDiagnostic) {
        $result.pacedCadenceConfirmed = [bool](Select-String -LiteralPath $log -Pattern '^V01_CADENCE paced$' -Quiet)
    }
    $delivery = @(Get-Content -LiteralPath $log | Where-Object { $_.StartsWith('V01_DELIVERY ') } |
        ForEach-Object { $_.Substring(13) | ConvertFrom-Json })
    $result.fixtureCommitted = $committed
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
    if (!$VisualDiagnosticOnly) {
        $stage = 'notification-center-open-failed'
        $anchor = [System.Windows.Forms.Form]::new()
        $anchor.Text = 'Shortcut Expert notification probe'
        $anchor.ShowInTaskbar = $false
        $anchor.Show()
        [System.Windows.Forms.Application]::DoEvents()
        $stage = 'notification-anchor-foreground-unconfirmed'
        if (![ShortcutExpert.ProbeWindow]::Activate($anchor.Handle)) { throw 'fixture-foreground-unconfirmed' }
        $stage = 'notification-center-input-failed'
        $centerInputSent = $true
        if (!(Send-CenterChord $anchor.Handle.ToInt64())) { throw 'center-open-input-failed' }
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
            Start-Sleep -Milliseconds 200
        } until ([DateTime]::UtcNow -ge $deadline)
        if ($candidateCenter) {
            $grid = 'NotificationCenterGrid'
            $gridReady = Wait-CenterGrid $candidateCenter $grid
            # Identify the center for cleanup even when the display wait failed.
            $roots = @(Read-CenterGrid $candidateCenter $grid)
            $centerWindow = $candidateCenter
            $centerConfirmed = Confirm-CenterWindow $candidateCenter $roots
            if ($roots.Count -eq 1 -and $gridReady) {
                $result.centerWinApp += @(Get-VisibleCenterNotices $roots[0] $candidateCenter $grid)
            }
            if (!$gridReady) { $result.errors += 'center-wait-unconfirmed' }
            if (!$centerConfirmed) { $result.errors += 'center-surface-unconfirmed' }
        }
    }
} catch {
    $result.errors += $stage
} finally {
    $env:COACH_E2E_VISUAL_BANNERS = $previousVisualBanners
    try { $null = Stop-VisualObservation $visualChild }
    catch { $result.errors += 'visual-observer-cleanup-failed' }
    try {
        if ($centerConfirmed -and [ShortcutExpert.ProbeWindow]::GetForegroundWindow().ToInt64() -eq $centerWindow) {
            if (!(Send-CenterChord $centerWindow)) { throw 'center-close-input-failed' }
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
exit (Get-NotificationProbeStatus)
