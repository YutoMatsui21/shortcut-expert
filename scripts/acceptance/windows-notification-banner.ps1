# A notification center row, an offscreen toast, or two unrelated text nodes are not a banner.
function Test-DisplayedElement($element) {
    return $element.isOffscreen -eq $false -and $element.width -gt 0 -and $element.height -gt 0
}

function Get-BannerEvidence($viewer, [string]$nonce, $expected, [scriptblock]$hit) {
    if ($viewer.automationId -cne 'ToastCenterScrollViewer' -or !(Test-DisplayedElement $viewer)) { return }
    foreach ($toast in $viewer.children) {
        if ($toast.automationId -cne 'NormalToastView' -or $toast.className -cne 'FlexibleToastView' -or
            $toast.type -cne 'Window' -or !(Test-DisplayedElement $toast)) { continue }
        $text = @($toast.children | Where-Object { $_.type -ceq 'Text' -and (Test-DisplayedElement $_) })
        $sender = @($text | Where-Object automationId -ceq 'SenderName')
        $title = @($text | Where-Object automationId -ceq 'Title')
        $body = @($text | Where-Object automationId -ceq 'MessageText')
        if ($sender.Count -ne 1 -or $sender[0].name -cne "Shortcut Expert E2E $nonce") { continue }
        if ($title.Count -ne 1 -or $body.Count -ne 1) { continue }
        foreach ($operation in @('W03', 'W04')) {
            $notice = $expected[$operation]
            if ($title[0].name -cne $notice.Title -or $body[0].name -cne $notice.Body) { continue }
            if ((& $hit $title[0]) -and (& $hit $body[0])) { $operation }
        }
    }
}

function Get-BannerWindows {
    # The UWP toast host may not appear among the desktop's top-level windows.
    $shell = @(Get-Process -Name ShellExperienceHost,ShellHost -ErrorAction SilentlyContinue | ForEach-Object Id)
    foreach ($screen in [System.Windows.Forms.Screen]::AllScreens) {
        $area = $screen.WorkingArea
        foreach ($offset in @(65, 130, 210)) {
            $window = [ShortcutExpert.ProbeWindow]::At($area.Right - 140, $area.Bottom - $offset)
            if ($window -ne [IntPtr]::Zero -and [ShortcutExpert.ProbeWindow]::Owner($window) -in $shell -and
                $window -ne [ShortcutExpert.ProbeWindow]::GetForegroundWindow()) { $window.ToInt64() }
        }
    }
}

function Find-VisibleBanners {
    foreach ($window in @(Get-BannerWindows | Sort-Object -Unique)) {
        $response = Invoke-ProbeCommand $WinApp "ui inspect -w $window --depth 5 --json"
        if ($response.ExitCode -ne 0) { continue }
        $tree = $response.Output | ConvertFrom-Json
        $hit = {
            param($element)
            $x = [int]($element.x + $element.width / 2)
            $y = [int]($element.y + $element.height / 2)
            return [ShortcutExpert.ProbeWindow]::At($x, $y).ToInt64() -eq $window
        }
        foreach ($root in $tree.windows.elements) {
            if (!(Test-DisplayedElement $root)) { continue }
            foreach ($viewer in $root.children) { Get-BannerEvidence $viewer $nonce $noticeText $hit }
        }
    }
}

# A center row is scoped by the visible per-run sender header. Never match
# a title in one notification with a body in a different row or group.
function Get-CenterEvidence($group, [string]$nonce, $expected) {
    if ($group.type -cne 'Group' -or $group.className -cne 'ListViewHeaderItem' -or !(Test-DisplayedElement $group)) { return }
    $titles = @($group.children | Where-Object {
        $_.type -ceq 'Text' -and $_.automationId -ceq 'Title' -and (Test-DisplayedElement $_)
    })
    if ($titles.Count -ne 1 -or $titles[0].name -cne "Shortcut Expert E2E $nonce") { return }
    foreach ($row in $group.children) {
        if ($row.type -cne 'ListItem' -or $row.className -cne 'ListViewItem' -or !(Test-DisplayedElement $row)) { continue }
        $text = @($row.children | Where-Object { $_.type -ceq 'Text' -and (Test-DisplayedElement $_) })
        $title = @($text | Where-Object automationId -ceq 'Title')
        if ($title.Count -ne 1) { continue }
        foreach ($operation in @('W03','W04')) {
            $notice = $expected[$operation]
            $bodies = @($text | Where-Object { $_.automationId -cne 'Title' -and $_.name -ceq $notice.Body })
            if ($title[0].name -ceq $notice.Title -and $bodies.Count -eq 1) { $operation }
        }
    }
}
