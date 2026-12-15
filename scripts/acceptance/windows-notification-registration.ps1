# The application only registers a fresh, run-specific AUMID. Windows 11
# can create two additional per-sender leaves even after History.Clear().
$senderPaths = [ordered]@{
    registration = "Software\Classes\AppUserModelId\$id"
    settings = "Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\$id"
    backup = "Software\Microsoft\Windows\CurrentVersion\PushNotifications\Backup\$id"
}
$senderValues = @{
    registration = @('DisplayName')
    settings = @('LastNotificationAddedTime','PeriodicNotificationCount')
    backup = @('appType','Setting','wnsId')
}

function Test-ProbeId {
    $nonce -cmatch '^[0-9a-f]{32}$' -and $id -ceq "local.shortcut-expert-e2e.$nonce"
}

function Test-EmptyRegistration {
    foreach ($path in $senderPaths.Values) {
        $existing = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path)
        if ($existing) {
            $existing.Dispose()
            return $false
        }
    }
    return $true
}

function Assert-FreshProbe {
    if (!(Test-ProbeId) -or !(Test-EmptyRegistration)) { throw 'notification-id-already-exists' }
    if (Test-Path -LiteralPath $work) { throw 'probe-directory-already-exists' }
}

function Test-SenderLeaf([string]$kind, [int]$children, [string[]]$names) {
    if ($children -ne 0 -or !$senderValues.ContainsKey($kind)) { return $false }
    foreach ($name in $names) {
        if ($name -cnotin $senderValues[$kind]) { return $false }
    }
    return $true
}

function Remove-SenderLeaf([string]$kind) {
    $path = $senderPaths[$kind]
    if (!$path.EndsWith("\$id", [StringComparison]::Ordinal)) { throw 'sender-path-changed' }
    $leaf = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($path)
    if (!$leaf) { return }
    try {
        if (!(Test-SenderLeaf $kind $leaf.SubKeyCount $leaf.GetValueNames())) { throw 'unknown-sender-data' }
    } finally { $leaf.Dispose() }
    # Never enumerate/delete other senders or recurse into a child key.
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($path, $false)
}

function Register-ProbeSender {
    Assert-FreshProbe
    $key = 'HKCU:\' + $senderPaths.registration
    New-Item -Path $key | Out-Null
    $script:keyCreated = $true
    New-ItemProperty -LiteralPath $key -Name DisplayName -Value $marker -Type String | Out-Null
}

function Confirm-ProbeSender {
    if (!(Test-ProbeId)) { throw 'invalid-sender' }
    $registration = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($senderPaths.registration)
    if (!$registration) { throw 'missing-sender' }
    try {
        $name = $registration.GetValue('DisplayName')
        if ($name -and $name -cne $marker) { throw 'sender-changed' }
    } finally { $registration.Dispose() }
}

function Clear-ProbeHistory {
    $history = [Windows.UI.Notifications.ToastNotificationManager]::History
    $history.Clear($id)
    $remaining = @($history.GetHistory($id) | ForEach-Object { $_ })
    if ($remaining.Count) { throw 'history-cleanup-unconfirmed' }
}

function Clear-ProbeSender {
    try { Clear-ProbeHistory }
    catch { $result.errors += 'history-cleanup-unconfirmed' }
    foreach ($kind in 'settings','backup','registration') {
        try { Remove-SenderLeaf $kind }
        catch { $result.errors += 'sender-leaf-cleanup-unconfirmed' }
    }
}

function Remove-ProbeRegistration {
    if (!$keyCreated) { return $true }
    try {
        Confirm-ProbeSender
        Clear-ProbeSender
        return (Test-EmptyRegistration) -and ($result.errors -notcontains 'history-cleanup-unconfirmed')
    } catch {
        $result.errors += 'registration-cleanup-unconfirmed'
        return $false
    }
}
