import { execFileSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync } from "node:fs";
import { resolve } from "node:path";
import { test } from "node:test";

void test(
  "native reports require hits from the right module for each child process boundary",
  { skip: process.platform !== "win32" },
  (t) => {
    mkdirSync(".tools/tests", { recursive: true });
    const directory = mkdtempSync(resolve(".tools/tests/native-reports-"));
    t.after(() => rmSync(directory, { recursive: true, force: true }));
    execFileSync(
      "pwsh",
      [
        "-NoProfile",
        "-NonInteractive",
        "-Command",
        String.raw`
  $ErrorActionPreference='Stop'
  $dir=$env:REPORT_FIXTURE
  $native=Join-Path $dir 'sonar-native-coverage.xml'
  $callbacks=Join-Path $dir 'sonar-observer-coverage.xml'
  $verify='./scripts/test/verify-native-coverage.ps1'

  function ModuleXml($name, $first, $second) {
    # A hit on test code or the same ID in another module cannot prove a production hit.
    $root = if ($second -eq 'Program.cs') { 'tests' } else { 'native-helper' }
    @"
    <module name="$name.dll"><source_files>
      <source_file id="0" path="D:\repo\native-helper\$first"/>
      <source_file id="1" path="D:\repo\$root\$second"/>
    </source_files><functions><function type_name="TaskbarQuery" name="RunWorker(int, bool)"><ranges>
      <range source_id="0" covered="yes"/><range source_id="1" covered="yes"/>
    </ranges></function></functions></module>
"@
  }
  function RequireFailure($reason) {
    try { & $verify -Directory $dir }
    catch {
      if (!$_.Exception.Message.Contains($reason)) { throw }
      return
    }
    throw "Coverage unexpectedly accepted: $reason"
  }

  $policy=ModuleXml 'WindowObserver.PolicyTests' 'Core\Policy.cs' 'Program.cs'
  $helper=ModuleXml 'WindowObserver' 'Core\ObserverHost.cs' 'Taskbar\TaskbarQuery.cs'
  $observer=ModuleXml 'ObserverFixtures' 'Core\Observer.cs' 'Window\CaptionHitTest.cs'
  "<results><modules>$policy$helper</modules></results>" | Set-Content -LiteralPath $native
  RequireFailure 'sonar-observer-coverage.xml'
  "<results><modules>$observer</modules></results>" | Set-Content -LiteralPath $callbacks
  & $verify -Directory $dir

  # Retain all covered files while removing the worker entry. A parent-only hit must fail.
  $validNative = Get-Content -LiteralPath $native -Raw
  $validNative.Replace('RunWorker(int, bool)', 'SelfTest()') | Set-Content -LiteralPath $native
  RequireFailure 'TaskbarQuery.cs'
  Set-Content -LiteralPath $native -Value $validNative

  foreach ($path in @($native, $callbacks)) {
    [xml]$xml = Get-Content -LiteralPath $path -Raw
    foreach ($module in $xml.results.modules.module) {
      foreach ($range in $module.SelectNodes('.//range')) {
        if ($module.name -eq 'WindowObserver.PolicyTests.dll' -and $range.source_id -eq '1') { continue }
        $range.covered = 'no'
        $xml.Save($path)
        RequireFailure $module.name
        $range.covered = 'yes'
      }
    }
    $xml.Save($path)
  }
  & $verify -Directory $dir
 `,
      ],
      { env: { ...process.env, REPORT_FIXTURE: directory }, windowsHide: true },
    );
  },
);
