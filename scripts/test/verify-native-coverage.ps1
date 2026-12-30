param([string]$Directory = '.tools')
$ErrorActionPreference = 'Stop'

# IDs are local to a module. The callback assembly links the same production
# files as the helper, so neither another module nor a source entry alone is proof.
function Assert-CoveredSource([xml]$Report, [string]$ModuleName, [string]$Source) {
    $module = $Report.SelectSingleNode("/results/modules/module[@name='$ModuleName']")
    $sourceIds = "ancestor::module/source_files/source_file[contains(@path, '$Source')]/@id"
    if (!$module -or !$module.SelectSingleNode(".//range[@covered='yes' and @source_id=$sourceIds]")) {
        throw "No covered production code for $ModuleName ($Source)"
    }
}

$native = [xml](Get-Content -LiteralPath (Join-Path $Directory 'sonar-native-coverage.xml') -Raw)
Assert-CoveredSource $native 'WindowObserver.PolicyTests.dll' '\native-helper\'
Assert-CoveredSource $native 'WindowObserver.dll' '\native-helper\Core\ObserverHost.cs'
Assert-CoveredSource $native 'WindowObserver.dll' '\native-helper\Taskbar\TaskbarQuery.cs'

$observer = [xml](Get-Content -LiteralPath (Join-Path $Directory 'sonar-observer-coverage.xml') -Raw)
Assert-CoveredSource $observer 'ObserverFixtures.dll' '\native-helper\Core\Observer.cs'
Assert-CoveredSource $observer 'ObserverFixtures.dll' '\native-helper\Window\CaptionHitTest.cs'
