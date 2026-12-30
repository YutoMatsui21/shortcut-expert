$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$tools = '.tools/sonar-coverage'
dotnet tool install --tool-path $tools dotnet-coverage --version 18.1.0
$collector = Join-Path $tools 'dotnet-coverage.exe'

# Keep the normal recursive suite and its Node-side assertions. The collector
# follows both dotnet run (PolicyTests) and the published helper's child workers.
& $collector collect `
    'node scripts/test/test.mjs native --test-concurrency=2' `
    --output-format xml --output .tools/sonar-native-coverage.xml

# Callback fixtures link the production sources but redirect Win32 to a test DLL.
& "$PSScriptRoot/../../tests/native/observer/build-win32-fixture.ps1"
& $collector collect `
    'dotnet run --project tests/native/observer/ObserverFixtures.csproj --configuration Release --disable-build-servers -- .tools/sonar-observer/observer-win32.dll' `
    --output-format xml --output .tools/sonar-observer-coverage.xml

& "$PSScriptRoot/verify-native-coverage.ps1"
