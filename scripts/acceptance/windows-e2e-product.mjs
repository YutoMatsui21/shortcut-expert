import { mkdir, readFile, rename, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { setTimeout as delay } from "node:timers/promises";
import { matchesWindowDiagnosticKeys } from "../../src/shared/window-diagnostics.ts";
import { developmentEnvironment } from "../dev/dev-environment.mjs";
import {
  DesktopDriver,
  ValidationFailure,
  driverFailure,
  until,
} from "./windows-e2e-driver.mjs";
import {
  cases,
  compareTrial,
  persistedCountsMatch,
} from "./windows-e2e-result.mjs";
import {
  checkSearchRecord,
  searchLaunchCodes,
  searchLaunchPassed,
} from "./windows-e2e-search-launch.mjs";
import { taskbarPointer, matchingTaskbarSlot } from "./windows-e2e-taskbar.mjs";

async function readStatus(data, sequence) {
  try {
    const path = join(data, `status-${sequence}.json`);
    const current = JSON.parse(await readFile(path, "utf8"));
    return current.sequence === sequence && current;
  } catch (error) {
    if (error.code === "ENOENT") return null;
    throw error;
  }
}

function productControl(data, driver, signal) {
  let sequence = 0;
  const status = (timeout) =>
    until(
      () => {
        driver.ensureRunning();
        return readStatus(data, sequence);
      },
      "app-status-timeout",
      signal,
      timeout,
    );

  async function send(action, payload, expected, progress) {
    sequence++;
    const file = join(data, "automation.tmp");
    await writeFile(file, JSON.stringify({ sequence, action, ...payload }));
    await rename(file, join(data, `control-${sequence}.json`));
    const current = await status();
    requireProductStatus(current, expected, progress);
    return current.results.at(-1);
  }

  return { status, send };
}

function requireProductStatus(
  { state, error, errorReason, results },
  expected,
  progress,
) {
  if (!error && state === expected) return;
  if (progress)
    progress.product = {
      state,
      error,
      errorReason,
      trialCount: results.length,
    };
  throw new ValidationFailure("app-control-rejected");
}

const unavailableTargets = new Set([
  "monitor-layout-unavailable",
  "taskbar-fixture-unavailable",
]);

async function targetReady(driver, progress) {
  const reply = await driver.ask("prepare");
  if (["target-not-foreground", "target-rendering"].includes(reply.state)) {
    progress.preparation = reply.data ?? reply.state;
    return false;
  }
  if (reply.state !== "target-ready") throw driverFailure(reply.state);
  return true;
}

async function prepareTarget(driver, action, signal, progress) {
  const created = await driver.ask(action);
  if (unavailableTargets.has(created.state))
    return { unavailable: created.state, topology: created.data };
  if (created.state !== "target-created") throw driverFailure(created.state);
  await until(
    () => targetReady(driver, progress),
    "target-focus-timeout",
    signal,
    action.startsWith("chrome-") ? 9000 : 2000,
  );
  return { taskbar: created.data };
}

const confirmation = {
  result: "not-observed",
  notification: "not-seen",
  equivalence: "not-tested",
};

const resultWait = {
  "close-dialog": 16_100,
  close: 16_100,
  "close-button": 16_100,
  taskbar: 2900,
  "taskbar-click": 2900,
  "taskbar-modifier": 2900,
  "taskbar-empty": 2900,
  "taskbar-cold": 3400,
};

async function prepareTrial(session, action, progress) {
  const { driver, signal } = session;
  const target = await prepareTarget(driver, action, signal, progress);
  if (!target.taskbar) return { ...target, slot: 1 };
  // Let the product's independent polling observe the newly added taskbar button.
  await delay(1000, undefined, { signal });
  target.taskbar.empty = action === "taskbar-empty";
  const pointer = taskbarPointer(action);
  let button = await matchingTaskbarSlot(session, target.taskbar, pointer);
  if (!button) {
    await delay(750, undefined, { signal });
    button = await matchingTaskbarSlot(session, target.taskbar, pointer);
  }
  return button
    ? { ...target, ...button }
    : { unavailable: "taskbar-slot-unconfirmed" };
}

async function armTrial({ control, signal }, action, { slot, taskbar }) {
  await control.send(
    "arm",
    {
      plan: {
        caseId: cases[action].caseId,
        application: "standard",
        state: "learning",
        secondaryState: "learning",
        paused: false,
        stopped: false,
        slot,
      },
    },
    "ARMED",
  );
  // The close policy resamples neutral key state on its 50ms timer.
  await delay(taskbar ? 1500 : 250, undefined, { signal });
}

async function inputCommand(session, action, { taskbar, slot, x, y }) {
  if (!taskbar) return "act";
  const next = await matchingTaskbarSlot(
    session,
    taskbar,
    taskbarPointer(action),
  );
  if (next?.slot !== slot) throw new ValidationFailure("taskbar-slot-changed");
  if (next.x !== x || next.y !== y)
    throw new ValidationFailure("taskbar-slot-changed");
  return x !== undefined ? `act-${x},${y}` : `act-${slot}`;
}

async function dismissAssist({ driver, signal }) {
  await driver.expect("dismissed", "dismiss-assist", 12_000);
  await until(
    async () => (await driver.ask("assist-state")).state === "target-ready",
    "snap-assist-still-open",
    signal,
    1800,
  );
}

async function measureAction({ driver, signal }, action) {
  // The close policy accepts up to 15s for the result and 1s for event delivery.
  await delay(resultWait[action] ?? 1750, undefined, { signal });
  return driver.expect(
    "measured",
    "measure",
    action.startsWith("chrome-") ? 18000 : 7000,
  );
}

async function captureTrial(session, action, progress) {
  const { driver, control } = session;
  progress.stage = "prepare";
  const target = await prepareTrial(session, action, progress);
  if (target.unavailable) return { action, ...target };
  progress.stage = "arm";
  await armTrial(session, action, target);
  progress.stage = "input";
  const command = await inputCommand(session, action, target);
  await driver.expect("injected", command, 18_000);
  progress.stage = "observe";
  const os = await measureAction(session, action);
  progress.os = os;
  progress.stage = "finish";
  const product = await control.send(
    "finish",
    { confirmation },
    "IDLE",
    progress,
  );
  if (!product) throw new ValidationFailure("app-result-missing");
  if (os.snapAssist) {
    progress.stage = "dismiss-assist";
    await dismissAssist(session);
  }
  return { action, os, product };
}

export function readPersistedCounts(data) {
  const db = new DatabaseSync(join(data, "records-v1", "records.sqlite"), {
    readOnly: true,
  });
  try {
    return db
      .prepare(
        "SELECT operation, SUM(mouse) AS mouse, SUM(key) AS key FROM counts GROUP BY operation ORDER BY operation",
      )
      .all();
  } finally {
    db.close();
  }
}

function isolatedEnvironment(data) {
  const env = {
    ...developmentEnvironment(),
    COACH_TEST_DATA_DIR: data,
  };
  delete env.ELECTRON_RUN_AS_NODE;
  delete env.ELECTRON_RENDERER_URL;
  return env;
}

async function stopProduct({ control, driver, signal }) {
  await control.send("end", {}, "CLOSED");
  await until(
    async () => {
      const state = await driver.ask("app-state");
      if (state.state === "app-running") return false;
      if (state.state !== "app-exit" || state.data !== 0)
        throw new ValidationFailure("app-shutdown-failed");
      return true;
    },
    "app-exit-timeout",
    signal,
  );
  await driver.expect("app-exit", "quit");
}

async function startSession(session, report) {
  report.inProgress = { stage: "startup" };
  await session.driver.expect("awaiting-activation");
  const activation = await session.grant(session.driver.pid);
  await session.driver.expect("started", activation);
  const ready = await session.control.status(15_000);
  requireProductStatus(ready, "IDLE", report.inProgress);
  if (!matchesWindowDiagnosticKeys(ready.diagnosticKeys))
    throw new ValidationFailure(
      "current-development-package-required",
      "unavailable",
    );
}

function trialActions({ selectedCases }, normalBuild) {
  return (
    selectedCases ??
    (normalBuild
      ? ["close", "maximize"]
      : ["close", "maximize", "right", "double"])
  );
}

function recordTrial(report, trial, normalBuild) {
  if (trial.unavailable) {
    (report.unavailable ??= []).push(trial);
    return;
  }
  const reason = compareTrial(
    trial.action,
    trial.os,
    trial.product,
    normalBuild,
  );
  report.trials.push({ ...trial, passed: reason === null, reason });
}

async function executeTrials(session, report, normalBuild) {
  await startSession(session, report);
  for (const action of trialActions(session, normalBuild)) {
    report.inProgress = { action };
    const trial = await captureTrial(session, action, report.inProgress);
    recordTrial(report, trial, normalBuild);
  }
  delete report.inProgress;
  await stopProduct(session);
}

export async function runBuild(config, options) {
  if (!config.selectedCases?.includes("taskbar-cold"))
    return measureBuild(config, options);
  if (config.selectedCases.length !== 1)
    throw new ValidationFailure("cold-requires-separate-run");
  return runShell(config, "taskbar-cold", options.report, (child) =>
    measureBuild({ ...config, ...child }, options),
  );
}

export async function runShell(config, shellRoute, report, measure) {
  const env = config.searchHelper
    ? { ...process.env, COACH_E2E_SEARCH_HELPER: config.searchHelper }
    : process.env;
  const driver = new DesktopDriver({ ...config, shellRoute }, env);
  let reason;
  let failure;
  try {
    await driver.expect("awaiting-activation");
    const activation = await config.grant(driver.pid);
    if (!measure) {
      // The pinned Start routes register and remove a fixture in two shell surfaces.
      const pinnedStart = /^(?:os-)?start-pinned-taskbar-/.test(shellRoute);
      await driver.expect(
        "shell-passed",
        activation,
        pinnedStart ? 150_000 : 90_000,
      );
    } else {
      const { token } = await driver.expect("pinned", activation, 35_000);
      reason = await measure({
        coldToken: token,
        grant: () => driver.handoff("activate"),
        resume: (command) => driver.expect("shell-passed", command, 35_000),
      });
    }
  } catch (error) {
    failure = error;
  } finally {
    report.shell = await driver.close(40_000);
  }
  // An existing system window can preclude an action without interrupting
  // the safe return to standby. Never convert that return into a pass.
  if (returnedSafely(report.shell))
    await config.resume(driver.handoff("resume"));
  if (failure) throw failure;
  if (!shellPassed(shellRoute, report.shell))
    throw new ValidationFailure("shell-evidence-mismatch");
  if (
    shellRoute in searchLaunchCodes &&
    !(await checkSearchRecord(config, shellRoute, report))
  )
    throw new ValidationFailure("search-sqlite-counts-mismatch");
  return reason;
}

function confirmed(proof, ...fields) {
  return fields.every((key) => proof?.[key] === true);
}

function guardPassed(route, guard) {
  if (guard?.route !== route || !confirmed(guard, "stopped", "neutral"))
    return false;
  if (route === "guard-switch") return guard.switchCancelled === true;
  if (route === "guard-start")
    return (
      guard.startRecovery === "start-restored" &&
      guard.startActivation === "esc-released"
    );
  return guardInputPassed(route, guard);
}

const rejectedPointer = { rejected: true, downs: 0, ups: 0 };
const releasedPress = { downVerified: true, downs: 1, ups: 1 };
const guardInputEvidence = new Map([
  ["guard-focus", rejectedPointer],
  ["guard-recipient", rejectedPointer],
  ["guard-release", releasedPress],
  ["guard-key", releasedPress],
  ["guard-idle", { ...releasedPress, rejected: true }],
]);

function guardInputPassed(route, guard) {
  const expected = guardInputEvidence.get(route);
  return (
    expected !== undefined &&
    Object.entries(expected).every(([field, value]) => guard[field] === value)
  );
}

function returnedSafely(proof) {
  return (
    proof?.interrupted === false &&
    proof.releaseUnconfirmed === false &&
    confirmed(proof, "foregroundRestored", "shellRestored")
  );
}

function launchPassed(route, proof) {
  if (!confirmed(proof, "fixtureStopped", "shortcutRemoved", "catalogRemoved"))
    return false;
  if (route === "taskbar-cold")
    return confirmed(
      proof.taskbar,
      "attempted",
      "stopped",
      "pinned",
      "unpinned",
      "restored",
    );
  return (
    ["start", "search", "search-click"].includes(route) &&
    proof.launch?.via === route &&
    confirmed(proof.launch, "newProcess", "visible")
  );
}

function startOsPassed(route, { launch, taskbar }) {
  return (
    launch?.via === route &&
    launch.activated === true &&
    launch.existing === route.endsWith("-existing-click") &&
    taskbar?.restored === true &&
    (!route.startsWith("os-start-pinned-") || launch.startPinRestored === true)
  );
}

function systemToolPassed(route, tool) {
  return tool?.route === route && confirmed(tool, "opened", "closed");
}

export function shellPassed(route, proof) {
  if (proof?.code !== 0 || !returnedSafely(proof)) return false;
  if (route.startsWith("os-start-") || route.startsWith("os-shift-"))
    return startOsPassed(route, proof);
  if (route.startsWith("guard-")) return guardPassed(route, proof.guard);
  if (route === "search-settings-read")
    return (
      proof.launch?.via === route &&
      confirmed(proof.launch, "shellItem", "helperItem")
    );
  if (route in searchLaunchCodes) return searchLaunchPassed(route, proof);
  if (["settings", "explorer", "task-manager"].includes(route))
    return systemToolPassed(route, proof.systemTool);
  return launchPassed(route, proof);
}

async function measureBuild(config, { normalBuild, data, report }) {
  const { signal } = config;
  await mkdir(data);
  signal.throwIfAborted();
  const driver = new DesktopDriver(config, isolatedEnvironment(data));
  const control = productControl(data, driver, signal);
  let failure;
  try {
    await executeTrials({ ...config, driver, control }, report, normalBuild);
  } catch (error) {
    failure = error;
  } finally {
    report.cleanup = await driver.close();
  }
  if (report.cleanup.reason) throw new ValidationFailure(report.cleanup.reason);
  if (failure) throw failure;
  verifyCleanup(report.cleanup);
  await config.resume(driver.handoff("resume"));
  const reason = verifyBuild(data, report, normalBuild);
  return (
    reason ?? (report.unavailable?.length ? "selected-case-unavailable" : null)
  );
}

function verifyCleanup(cleanup) {
  const checks = [
    cleanup.code === 0,
    !cleanup.interruption,
    confirmed(
      cleanup,
      "foregroundRestored",
      "browserStopped",
      "winAppTerminated",
    ),
  ];
  if (!checks.every(Boolean))
    throw new ValidationFailure("driver-cleanup-unconfirmed");
}

function verifyBuild(data, report, normalBuild) {
  report.persistedCounts = readPersistedCounts(data);
  const failed = report.trials.find((trial) => !trial.passed);
  if (failed) return failed.reason;
  if (
    !persistedCountsMatch(
      report.persistedCounts,
      normalBuild,
      report.trials.map(({ action }) => action),
    )
  )
    return "sqlite-counts-mismatch";
  return null;
}
