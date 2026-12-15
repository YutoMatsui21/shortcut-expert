import { mkdir, readFile, rename, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { setTimeout as delay } from "node:timers/promises";
import { matchesWindowDiagnosticKeys } from "../../src/shared/window-diagnostics.ts";
import { developmentEnvironment } from "../dev/dev-environment.mjs";
import {
  observerTaskbarSlot,
  winAppTaskbarSlot,
} from "./windows-e2e-build.mjs";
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

function productControl(data, driver, signal) {
  let sequence = 0;
  const status = (timeout) =>
    until(
      async () => {
        driver.ensureRunning();
        try {
          const current = JSON.parse(
            await readFile(join(data, `status-${sequence}.json`), "utf8"),
          );
          return current.sequence === sequence && current;
        } catch (error) {
          if (error.code === "ENOENT") return null;
          throw error;
        }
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

async function prepareTarget(driver, action, signal) {
  const created = await driver.ask(action);
  if (unavailableTargets.has(created.state))
    return { unavailable: created.state };
  if (created.state !== "target-created") throw driverFailure(created.state);
  await until(
    async () => {
      const reply = await driver.ask("prepare");
      if (reply.state === "target-not-foreground") return false;
      if (reply.state !== "target-ready") throw driverFailure(reply.state);
      return true;
    },
    "target-focus-timeout",
    signal,
    2000,
  );
  return { taskbar: created.data };
}

const confirmation = {
  result: "not-observed",
  notification: "not-seen",
  equivalence: "not-tested",
};

const resultWait = { close: 16_100, taskbar: 2900, "taskbar-click": 2900 };

async function matchingTaskbarSlot(
  { winapp, observer, signal },
  target,
  pointer,
) {
  const cli = await winAppTaskbarSlot(winapp, { ...target, pointer }, signal);
  const native = await observerTaskbarSlot(observer, target, signal);
  if (!cli || (pointer ? cli.slot : cli) !== native) return null;
  return pointer ? cli : { slot: cli };
}

async function prepareTrial(session, action) {
  const { driver, signal } = session;
  const target = await prepareTarget(driver, action, signal);
  if (!target.taskbar) return { ...target, slot: 1 };
  // Let the product's independent polling observe the newly added taskbar button.
  await delay(1000, undefined, { signal });
  const pointer = action === "taskbar-click";
  let button = await matchingTaskbarSlot(session, target.taskbar, pointer);
  if (!button) {
    await delay(750, undefined, { signal });
    button = await matchingTaskbarSlot(session, target.taskbar, pointer);
  }
  return button
    ? { ...target, ...button }
    : { unavailable: "taskbar-slot-unconfirmed" };
}

async function captureTrial(session, action, progress) {
  const { driver, control, signal } = session;
  progress.stage = "prepare";
  const { unavailable, taskbar, slot, x, y } = await prepareTrial(
    session,
    action,
  );
  if (unavailable) return { action, unavailable };
  progress.stage = "arm";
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
  progress.stage = "input";
  if (taskbar) {
    const next = await matchingTaskbarSlot(
      session,
      taskbar,
      action === "taskbar-click",
    );
    if (next?.slot !== slot || next?.x !== x || next?.y !== y)
      throw new ValidationFailure("taskbar-slot-changed");
  }
  await driver.expect(
    "injected",
    x !== undefined ? `act-${x},${y}` : taskbar ? `act-${slot}` : "act",
  );
  // The close policy accepts up to 15s for the result and 1s for event delivery.
  progress.stage = "observe";
  await delay(resultWait[action] ?? 1750, undefined, { signal });
  const os = await driver.expect("measured", "measure");
  progress.os = os;
  progress.stage = "finish";
  const product = await control.send(
    "finish",
    { confirmation },
    "IDLE",
    progress,
  );
  if (!product) throw new ValidationFailure("app-result-missing");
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
    WINAPP_CLI_TELEMETRY_OPTOUT: "1",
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

async function executeTrials(session, report, normalBuild) {
  report.inProgress = { stage: "startup" };
  await session.driver.expect("awaiting-activation");
  await session.driver.expect("started", "activate");
  const ready = await session.control.status(15_000);
  requireProductStatus(ready, "IDLE", report.inProgress);
  if (!matchesWindowDiagnosticKeys(ready.diagnosticKeys))
    throw new ValidationFailure(
      "current-development-package-required",
      "unavailable",
    );
  const actions =
    session.selectedCases ??
    (normalBuild
      ? ["close", "maximize"]
      : ["close", "maximize", "right", "double"]);
  if (session.extended)
    actions.push(
      "switch",
      "restore",
      "snap-left",
      "snap-right",
      "quarter-left",
      "move-right",
      "move-unaligned",
      "taskbar",
    );
  for (const action of actions) {
    report.inProgress = { action };
    const trial = await captureTrial(session, action, report.inProgress);
    if (trial.unavailable) {
      (report.unavailable ??= []).push(trial);
      continue;
    }
    const reason = compareTrial(action, trial.os, trial.product, normalBuild);
    report.trials.push({ ...trial, passed: reason === null, reason });
  }
  delete report.inProgress;
  await stopProduct(session);
}

export async function runBuild(config, { normalBuild, data, report }) {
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
  const reason = verifyBuild(data, report, normalBuild);
  return (
    reason ??
    (config.selectedCases && report.unavailable?.length
      ? "advanced-case-unavailable"
      : null)
  );
}

function verifyBuild(data, report, normalBuild) {
  if (report.cleanup.code !== 0)
    throw new ValidationFailure("driver-cleanup-unconfirmed");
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
