param(
    [long]$Window,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Nonce,
    [ValidateSet('verify','expand')][string]$Action
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$subtree = [System.Windows.Automation.TreeScope]::Descendants
$children = [System.Windows.Automation.TreeScope]::Children
function Match-Property($property, $value) {
    [System.Windows.Automation.PropertyCondition]::new($property, $value)
}
function Get-TestGroupClass {
    $class = [System.Windows.Automation.AutomationElement]::ClassNameProperty
    $type = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
    [System.Windows.Automation.AndCondition]::new(
        (Match-Property $class 'ListViewHeaderItem'),
        (Match-Property $type ([System.Windows.Automation.ControlType]::Group))
    )
}
function Get-TestGroupTitle {
    $name = [System.Windows.Automation.AutomationElement]::NameProperty
    $type = [System.Windows.Automation.AutomationElement]::ControlTypeProperty
    [System.Windows.Automation.AndCondition]::new(
        (Match-Property $id 'Title'),
        (Match-Property $name "Shortcut Expert E2E $Nonce"),
        (Match-Property $type ([System.Windows.Automation.ControlType]::Text))
    )
}
function Expand-VerifiedGroup($group, $testTitle) {
    $expand = $group.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($expand.Current.ExpandCollapseState -eq 'Expanded') { return $true }
    if ($expand.Current.ExpandCollapseState -notin 'Collapsed','PartiallyExpanded' -or
        $group.FindAll($children, $testTitle).Count -ne 1) { return $false }
    $expand.Expand()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($expand.Current.ExpandCollapseState -eq 'Expanded') { return $true }
        Start-Sleep -Milliseconds 50
    } until ($clock.ElapsedMilliseconds -ge 1000)
    return $false
}
try {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Window)
    $id = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
    $grids = $root.FindAll($subtree, (Match-Property $id 'NotificationCenterGrid'))
    if ($grids.Count -ne 1 -or $grids[0].Current.IsOffscreen) { exit 2 }
    if ($Action -eq 'verify') { exit 0 }
    $testTitle = Get-TestGroupTitle
    $matches = @($grids[0].FindAll($subtree, (Get-TestGroupClass)) | Where-Object {
        !$_.Current.IsOffscreen -and $_.FindAll($children, $testTitle).Count -eq 1
    })
    if ($matches.Count -eq 1 -and (Expand-VerifiedGroup $matches[0] $testTitle)) { exit 0 }
    exit 2
} catch { exit 2 }
