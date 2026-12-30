import { createHash } from "node:crypto";
import { readFile, mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import {
  build,
  buildTestHelper,
  preflight,
  preparePackage,
  stageHelper,
  verifyDriverInput,
} from "./windows-e2e-build.mjs";
import { DesktopDriver, ValidationFailure } from "./windows-e2e-driver.mjs";
import { runBuild, runShell } from "./windows-e2e-product.mjs";
import {
  productTrials,
  regressionBatches,
  selectWindowsE2ECases,
} from "./windows-e2e-result.mjs";
import { searchLaunchCodes } from "./windows-e2e-search-launch.mjs";
import { winAppVersion } from "./windows-e2e-taskbar.mjs";

const interruption = new AbortController();
const { signal } = interruption;
const interrupt = () => interruption.abort();
const root = resolve(".tools/validation/windows-e2e");

const runModes = new Set([
  "--check",
  "--check-input-consented",
  "--compile-only",
]);
const menuRoutes = ["start", "search"];
const shellRoutes = [
  ...menuRoutes,
  "search-click",
  "search-settings-read",
  "os-shift-key-taskbar-additional-click",
  "os-shift-mouse-taskbar-additional-click",
  "os-start-all-taskbar-cold-click",
  "os-start-all-taskbar-existing-click",
  "os-start-all-taskbar-additional-click",
  "os-start-pinned-taskbar-cold-click",
  "os-start-pinned-taskbar-existing-click",
  ...Object.keys(searchLaunchCodes),
  "settings",
  "explorer",
  "task-manager",
  "guard-focus",
  "guard-recipient",
  "guard-release",
  "guard-key",
  "guard-idle",
  "guard-start",
  "guard-switch",
];
function invalidOptions() {
  throw new ValidationFailure(
    "consent-or-required-arguments-missing",
    "unavailable",
  );
}

function cliPath(option, path) {
  if (option !== "--winapp" || !path) invalidOptions();
  return resolve(path);
}

function shellOptions([option, path, selection]) {
  const winapp = cliPath(option, path);
  if (selection === undefined) return { winapp, routes: menuRoutes };
  if (!selection.startsWith("--case=")) invalidOptions();
  const routes = selection.slice(7).split(",");
  if (!routes.every((route) => shellRoutes.includes(route))) invalidOptions();
  return { winapp, routes };
}

function selectProductCases(selection) {
  if (selection === undefined || selection === "--regression") return null;
  if (!selection.startsWith("--case=")) invalidOptions();
  return selectWindowsE2ECases(selection.slice(7)) ?? invalidOptions();
}

function packageOptions([option, path, cli, binary, selection]) {
  if (option !== "--package-dir" || !path) invalidOptions();
  return {
    packageDir: resolve(path, "win-unpacked"),
    winapp: cliPath(cli, binary),
    regression: selection === "--regression",
    selectedCases: selectProductCases(selection),
  };
}

function options([mode, ...rest]) {
  if (runModes.has(mode) && rest.length === 0) return { mode };
  const repeat = rest.at(-1) === "--repeat=2" ? 2 : 1;
  if (repeat === 2) rest.pop();
  if (mode === "--shell-consented" && rest.length <= 3)
    return { mode, repeat, ...shellOptions(rest) };
  if (mode === "--run-consented" && rest.length <= 5)
    return { mode, repeat, ...packageOptions(rest) };
  return invalidOptions();
}

function requiresOwnProcess(name) {
  return name === "taskbar-cold" || name.startsWith("chrome-");
}

function canAppend(group, action) {
  if (!group || group.length >= 5) return false;
  return !requiresOwnProcess(action) && !requiresOwnProcess(group[0]);
}

function batches(config) {
  const selection = config.regression
    ? config.displayCases
    : config.selectedCases;
  if (!selection) return [null];
  const groups = [];
  for (const action of selection) {
    const previous = groups.at(-1);
    if (canAppend(previous, action)) previous.push(action);
    else groups.push([action]);
  }
  return config.regression ? [...regressionBatches, ...groups] : groups;
}

function* iterations(items, repeat) {
  for (const [index, item] of items.entries()) {
    for (let iteration = 1; iteration <= repeat; iteration++)
      yield { index, item, iteration };
  }
}

function trialReport(report, index, iteration) {
  if (!report.runs) return report;
  const result = { batch: index + 1, iteration, trials: [] };
  report.runs.push(result);
  return result;
}

function checkResult(reason) {
  if (!reason) return;
  const status =
    reason === "selected-case-unavailable" ? "unavailable" : "failed";
  throw new ValidationFailure(reason, status);
}

async function runTrials(desktop, plan, work, report) {
  for (const { index, selectedCases, normalBuild, iteration } of plan) {
    const key = normalBuild ? "normal" : "test";
    if (iteration === 1) await stageHelper(desktop.files, normalBuild);
    report[key] ??= desktop.singleTrial ? { trials: [] } : { runs: [] };
    await desktop.grant();
    const reason = await runBuild(
      { ...desktop, selectedCases },
      {
        normalBuild,
        data: join(work, `data-${normalBuild}-${index}-${iteration}`),
        report: trialReport(report[key], index, iteration),
      },
    );
    checkResult(reason);
  }
}

async function runPackage(desk, config, work, report) {
  const files = await preparePackage(config.packageDir, work, signal);
  report.build = files.identity;
  const groups = batches(config);
  if (config.regression) report.plannedBatches = groups;
  const plan = [...productTrials(groups, config.repeat)];
  const desktop = {
    ...desk,
    files,
    singleTrial: groups.length === 1 && config.repeat === 1,
    app: files.app,
    observer: join(files.helper, "WindowObserver.exe"),
  };
  await runTrials(desktop, plan, work, report);
}

async function restoreStandby(driver, report) {
  try {
    if (!signal.aborted) await driver.expect("restored", "restore");
  } finally {
    report.standby = await driver.close();
  }
  if (report.standby.code !== 0)
    throw new ValidationFailure("standby-cleanup-unconfirmed");
}

async function withStandby(config, report, run) {
  const driver = new DesktopDriver({ ...config, standby: true }, process.env);
  let failure;
  try {
    await driver.expect("awaiting-activation");
    report.displays = await driver.expect("standing-by", "activate");
    await run({
      grant: async (pid) => {
        if (!pid) return driver.expect("standing-by", "check");
        await driver.expect("standing-by", `grant-${pid}`);
        return driver.handoff("activate");
      },
      resume: (command) => driver.expect("standing-by", command),
    });
  } catch (error) {
    failure = error;
  } finally {
    try {
      await restoreStandby(driver, report);
    } catch (error) {
      failure ??= error;
    }
  }
  if (failure) throw failure;
}

function recordFailure(report, error) {
  if (error instanceof ValidationFailure) {
    Object.assign(report, {
      status: error.status,
      reason: error.message,
      windowsError: error.windowsError,
    });
  } else if (signal.aborted) {
    Object.assign(report, { status: "failed", reason: "interrupted" });
  } else {
    Object.assign(report, {
      status: "failed",
      reason: "validation-setup-or-io-failed",
    });
  }
}

async function runShellTrials(desk, config, report) {
  report.runs = [];
  for (const { item: route, iteration } of iterations(
    config.routes,
    config.repeat,
  )) {
    await desk.grant();
    const result = { route, iteration };
    report.runs.push(result);
    await runShell(desk, route, result);
    result.passed = true;
  }
}

async function runDesktop(driverPath, config, work, report) {
  const { mode, winapp } = config;
  const shellHelperDir = config.routes?.some(
    (route) => route in searchLaunchCodes,
  )
    ? await buildTestHelper(work, signal)
    : undefined;
  const searchHelper = shellHelperDir
    ? join(shellHelperDir, "WindowObserver.exe")
    : undefined;
  if (shellHelperDir)
    report.shellHelperSha256 = createHash("sha256")
      .update(await readFile(join(shellHelperDir, "WindowObserver.dll")))
      .digest("hex");
  const desk = { driverPath, signal, winapp, searchHelper, work };
  await withStandby(desk, report, async (handoff) => {
    await preflight(driverPath, signal, true);
    if (mode === "--run-consented")
      return runPackage(
        { ...desk, ...handoff },
        { ...config, displayCases: report.displays.available },
        work,
        report,
      );
    await runShellTrials({ ...desk, ...handoff }, config, report);
  });
}

async function run(report, work, config) {
  const driver = await build(work, "driver", signal);
  if (config.mode === "--compile-only") {
    await verifyDriverInput(driver.executable, signal);
    await buildTestHelper(work, signal);
    return;
  }
  if (!config.winapp)
    return preflight(
      driver.executable,
      signal,
      config.mode === "--check-input-consented",
      report,
    );
  report.winappVersion = await winAppVersion(config.winapp, signal);
  report.driverSha256 = createHash("sha256")
    .update(await readFile(join(driver.folder, "WindowsE2E.dll")))
    .digest("hex");
  await runDesktop(driver.executable, config, work, report);
}

async function clean(work, report) {
  try {
    await rm(work, {
      recursive: true,
      force: true,
      maxRetries: 3,
      retryDelay: 250,
    });
  } catch {
    Object.assign(report, { status: "failed", workCleanup: "failed" });
  }
}

const report = { schema: 3, status: "passed" };
let reportFile;
process.on("SIGINT", interrupt);
process.on("SIGTERM", interrupt);
try {
  const config = options(process.argv.slice(2));
  report.mode = config.mode;
  report.repeat = config.repeat;
  report.regression = config.regression;
  if (process.platform !== "win32" || process.arch !== "x64")
    throw new ValidationFailure("windows-x64-required", "unavailable");
  await mkdir(root, { recursive: true });
  const directory = await mkdtemp(join(root, "run-"));
  const work = join(directory, "work");
  reportFile = join(directory, "report.json");
  try {
    await run(report, work, config);
  } finally {
    await clean(work, report);
  }
} catch (error) {
  recordFailure(report, error);
} finally {
  process.removeListener("SIGINT", interrupt);
  process.removeListener("SIGTERM", interrupt);
}
if (reportFile)
  await writeFile(reportFile, JSON.stringify(report, null, 2) + "\n");
console.log(
  JSON.stringify({
    status: report.status,
    reason: report.reason,
    report: reportFile,
  }),
);
process.exitCode = { passed: 0, failed: 1, unavailable: 2 }[report.status];
