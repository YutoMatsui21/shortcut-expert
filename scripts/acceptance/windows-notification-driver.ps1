# Fail before registering an identity or starting a legacy --os-notification-acceptance package.
function Test-ProbeIsolation([string]$contents) {
    return $contents.Contains('--isolated-notification-probe') -and $contents.Contains('COACH_E2E_NOTIFICATION_ID')
}

function Assert-ProbePackage([string]$executable) {
    $resources = Join-Path (Split-Path -Parent $executable) 'resources/app.asar'
    $source = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($resources))
    if (!(Test-ProbeIsolation $source)) { throw 'isolated-notification-package-required' }
}

function New-CenterDriver {
    $project = Join-Path $probeDirectory '../../validation/windows-e2e/WindowsE2E.csproj'
    $driver = Join-Path $work 'driver'
    $artifacts = Join-Path $work 'driver-build'
    & dotnet publish $project -c Release -r win-x64 --self-contained true --artifacts-path $artifacts -o $driver | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'notification-driver-build' }
    $path = Join-Path $driver 'WindowsE2E.exe'
    if ((Invoke-ProbeCommand $path '--input-self-test').ExitCode -ne 0) { throw 'notification-driver-preflight' }
    return $path
}

function Read-CenterEvent($process, [string]$expected) {
    $message = $process.StandardOutput.ReadLineAsync()
    if (!$message.Wait(20000)) { throw 'notification-driver-timeout' }
    $event = $message.Result | ConvertFrom-Json
    if ($event.state -cne $expected) { throw 'notification-driver-state' }
    return $event.data
}

function Start-CenterDriver([string]$driverPath) {
    $arguments = '--shell-consented notification-center "' + $WinApp + '"'
    $start = [Diagnostics.ProcessStartInfo]::new($driverPath, $arguments)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardInput = $true
    return [Diagnostics.Process]::Start($start)
}

function Read-ProbeCenter($process) {
    $null = Read-CenterEvent $process 'awaiting-activation'
    Assert-InitialForeground
    $process.StandardInput.WriteLine('activate')
    $opened = Read-CenterEvent $process 'center-open'
    $window = [long]$opened.window
    $centerInput = [ShortcutExpert.ProbeWindow]::LastInput()
    if (!$window -or !(Test-CenterActive $window)) { throw 'center-interrupted' }
    $grid = 'NotificationCenterGrid'
    if (!(Wait-CenterGrid $window $grid)) { throw 'center-wait-unconfirmed' }
    $roots = @(Read-CenterGrid $window $grid)
    if ($roots.Count -ne 1 -or !(Test-CenterActive $window)) { throw 'center-surface-unconfirmed' }
    $result.centerWinApp = @(Get-VisibleCenterNotices $roots[0] $window $grid)
    if (!(Test-CenterActive $window)) { throw 'center-interrupted' }
}

function Stop-CenterDriver($process) {
    if (!$process) { return $true }
    try {
        $process.StandardInput.WriteLine('restore')
        $restored = Read-CenterEvent $process 'cleanup'
        $null = Read-CenterEvent $process 'shell-passed'
        if (!$process.WaitForExit(5000)) { return $false }
        return $process.ExitCode -eq 0 -and $restored.foregroundRestored -eq $true -and
            $restored.interrupted -eq $false -and $restored.shellRestored -eq $true
    } catch {
        return $false
    } finally {
        # On disconnect the driver stops new presses and recovers its own input.
        $process.StandardInput.Dispose()
        [void]$process.WaitForExit(15000)
        $process.Dispose()
    }
}
