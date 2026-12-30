import assert from "node:assert/strict";
import { test } from "node:test";
import { startupMode } from "../../../src/main/startup-mode.ts";

void test("isolated automation suppresses desktop UI only in final validation", () => {
  const automation = "--isolated-automation";
  const natural = "--final-natural-acceptance";
  const run = startupMode([natural, automation]);
  assert.equal(run.isolatedAutomation, true);
  assert.equal(run.validation, true);
  assert.equal(run.background, true);
  assert.equal(run.systemNotifications, false);
  assert.equal(run.showTray, false);
  assert.equal(startupMode([automation]).systemNotifications, true);
  assert.equal(startupMode([natural]).systemNotifications, true);
  assert.equal(
    startupMode([natural, automation, "--coach-smoke"]).isolatedAutomation,
    false,
  );
});

void test("the isolated notification probe requires the real V01 runner", () => {
  const flag = "--isolated-notification-probe";
  assert.equal(startupMode([flag]).isolatedNotificationProbe, false);
  assert.equal(startupMode([flag, "--coach-smoke"]).systemNotifications, false);
  const probe = startupMode([flag, "--os-notification-acceptance"]);
  assert.equal(probe.isolatedNotificationProbe, true);
  assert.equal(probe.systemNotifications, true);
  assert.equal(probe.showTray, false);
});

test("sign-in startup is an explicit background route; fixture and manual entries remain separate", () => {
  assert.equal(startupMode([]).background, false);
  assert.equal(startupMode(["--login-startup"]).background, true);
  assert.equal(startupMode(["shortcut-expert-login-startup"]).background, true);
  assert.equal(
    startupMode(["--coach-smoke", "--login-startup"]).background,
    false,
  );
});

test("native caption diagnostics are separately opt-in; final acceptance defaults to the normal observer", () => {
  for (const argv of [
    [],
    ["--caption-diagnostics"],
    ["--final-natural-acceptance"],
    ["--w01-natural-acceptance", "--caption-diagnostics"],
    ["--coach-smoke", "--final-natural-acceptance", "--caption-diagnostics"],
  ])
    assert.equal(startupMode(argv).windowDiagnostics, false);
  assert.equal(
    startupMode(["--final-natural-acceptance", "--caption-diagnostics"])
      .windowDiagnostics,
    true,
  );
});

test("secondary runner flags cannot enable fixtures, mock notifications or legacy storage", () => {
  for (const argv of [
    [],
    ["--activation-smoke", "--activation-failure-smoke"],
    ["--comparison-smoke"],
    ["--settings-smoke"],
    ["--ui-acceptance-exit"],
    ["--observe-consented"],
  ]) {
    const mode = startupMode(argv);
    assert.equal(mode.validation, false);
    assert.equal(mode.fixture, false);
    assert.equal("legacyRepository" in mode, false);
    assert.equal(mode.activationFailure, false);
    assert.equal(mode.comparison, false);
    assert.equal(mode.systemNotifications, true);
    assert.equal(mode.showTray, true);
  }
});

test("fixture entry points retain storage, notification and tray policies", () => {
  const legacy = startupMode(["--coach-smoke"]);
  assert.equal("legacyRepository" in legacy, false);
  assert.equal(legacy.validation, true);
  assert.equal(legacy.storageE2E, false);
  assert.equal(startupMode(["--storage-smoke"]).storageE2E, true);
  assert.equal(legacy.systemNotifications, false);
  assert.equal(legacy.showTray, false);
  for (const flag of [
    "--storage-smoke",
    "--migration-smoke",
    "--ui-acceptance",
    "--os-notification-acceptance",
  ]) {
    const mode = startupMode([flag]);
    assert.equal(mode.validation, true);
    assert.equal(mode.fixture, true);
    assert.equal("legacyRepository" in mode, false);
    assert.equal(
      mode.systemNotifications,
      flag === "--os-notification-acceptance",
    );
    assert.equal(mode.showTray, flag.endsWith("-acceptance"));
  }
  for (const operation of ["w01", "w08", "w12"]) {
    const mode = startupMode([`--${operation}-natural-acceptance`]);
    assert.equal(mode.validation, true);
    assert.equal(
      mode.fixture,
      false,
      "natural acceptance must use the real observer",
    );
    assert.equal("legacyRepository" in mode, false);
    assert.equal(mode.systemNotifications, true);
  }
});
