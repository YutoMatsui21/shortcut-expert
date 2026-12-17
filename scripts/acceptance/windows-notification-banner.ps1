# A notification center row, an offscreen toast, or two unrelated text nodes are not a banner.
function Test-DisplayedElement($element) {
    return $element.isOffscreen -eq $false -and $element.width -gt 0 -and $element.height -gt 0
}

function Test-NoticeElement($element, $type, $class) {
    return $element.type -ceq $type -and $element.className -ceq $class -and (Test-DisplayedElement $element)
}

function Get-VisibleText($parent) {
    $parent.children | Where-Object { $_.type -ceq 'Text' -and (Test-DisplayedElement $_) }
}

function Test-NoticeSender($text, [string]$id, [string]$nonce) {
    $sender = @($text | Where-Object automationId -ceq $id)
    return $sender.Count -eq 1 -and $sender[0].name -ceq "Shortcut Expert E2E $nonce"
}

function Get-NoticeTitle($text, $expected) {
    $titles = @($text | Where-Object automationId -ceq 'Title')
    if ($titles.Count -ne 1) { return }
    foreach ($operation in @('W03','W04')) {
        if ($titles[0].name -ceq $expected[$operation].Title) {
            return @{ Operation = $operation; Title = $titles[0]; Body = $expected[$operation].Body }
        }
    }
}

function Get-ToastOperation($text, $expected, [scriptblock]$hit) {
    $notice = Get-NoticeTitle $text $expected
    if (!$notice) { return }
    $body = @($text | Where-Object automationId -ceq 'MessageText')
    if ($body.Count -ne 1 -or $body[0].name -cne $notice.Body) { return }
    if ((& $hit $notice.Title) -and (& $hit $body[0])) { $notice.Operation }
}

function Test-VisibleToast($toast) {
    return $toast.automationId -ceq 'NormalToastView' -and (Test-NoticeElement $toast Window FlexibleToastView)
}

function Get-BannerEvidence($viewer, [string]$nonce, $expected, [scriptblock]$hit) {
    if ($viewer.automationId -cne 'ToastCenterScrollViewer' -or !(Test-DisplayedElement $viewer)) { return }
    foreach ($toast in $viewer.children) {
        if (!(Test-VisibleToast $toast)) { continue }
        $text = @(Get-VisibleText $toast)
        if (Test-NoticeSender $text 'SenderName' $nonce) { Get-ToastOperation $text $expected $hit }
    }
}

function Get-ShellWindowAt($area, $offset, $shell) {
    $window = [ShortcutExpert.ProbeWindow]::At($area.Right - 140, $area.Bottom - $offset)
    if ($window -eq [IntPtr]::Zero) { return }
    if ([ShortcutExpert.ProbeWindow]::Owner($window) -notin $shell) { return }
    if ($window -ne [ShortcutExpert.ProbeWindow]::GetForegroundWindow()) { $window.ToInt64() }
}

function Get-BannerWindows {
    # The UWP toast host may not appear among the desktop's top-level windows.
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost -ErrorAction SilentlyContinue | ForEach-Object Id)
    foreach ($screen in [System.Windows.Forms.Screen]::AllScreens) {
        $area = $screen.WorkingArea
        foreach ($offset in @(65, 130, 210)) {
            Get-ShellWindowAt $area $offset $shell
        }
    }
}

function Test-WindowHit($element, [long]$window) {
    $x = [int]($element.x + $element.width / 2)
    $y = [int]($element.y + $element.height / 2)
    return [ShortcutExpert.ProbeWindow]::At($x, $y).ToInt64() -eq $window
}

function Get-WindowToasts([long]$window) {
    $response = Invoke-ProbeCommand $WinApp "ui inspect -w $window --depth 5 --json"
    if ($response.ExitCode -ne 0) { return }
    $tree = $response.Output | ConvertFrom-Json
    $hit = { param($element) Test-WindowHit $element $window }
    foreach ($root in $tree.windows.elements) {
        if (!(Test-DisplayedElement $root)) { continue }
        foreach ($viewer in $root.children) { Get-BannerEvidence $viewer $nonce $noticeText $hit }
    }
}

function Find-VisibleBanners {
    foreach ($window in @(Get-BannerWindows | Sort-Object -Unique)) { Get-WindowToasts $window }
}

function Get-RowOperation($row, $expected, [scriptblock]$hit) {
    if (!(Test-NoticeElement $row ListItem ListViewItem)) { return }
    $text = @(Get-VisibleText $row)
    $notice = Get-NoticeTitle $text $expected
    if (!$notice) { return }
    $bodies = @($text | Where-Object { $_.automationId -cne 'Title' -and $_.name -ceq $notice.Body })
    if ($bodies.Count -ne 1) { return }
    if ((& $hit $notice.Title) -and (& $hit $bodies[0])) { $notice.Operation }
}

# A center row is scoped by the visible per-run sender header. Never match
# a title in one notification with a body in a different row or group.
function Get-CenterEvidence($group, [string]$nonce, $expected, [scriptblock]$hit) {
    if (!(Test-NoticeElement $group Group ListViewHeaderItem)) { return }
    if (!(Test-NoticeSender @(Get-VisibleText $group) 'Title' $nonce)) { return }
    foreach ($row in $group.children) { Get-RowOperation $row $expected $hit }
}
