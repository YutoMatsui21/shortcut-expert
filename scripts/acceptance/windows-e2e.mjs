import { createHash } from "node:crypto";
import {
  cp,
  readFile,
  mkdir,
  mkdtemp,
  rename,
  rm,
  writeFile,
} from "node:fs/promises";
import { join, resolve } from "node:path";
import {
  build,
  buildTestHelper,
  preflight,
  preparePackage,
  verifyDriverInput,
  winAppVersion,
} from "./windows-e2e-build.mjs";
import { DesktopDriver, ValidationFailure } from "./windows-e2e-driver.mjs";
import { runBuild, runShell } from "./windows-e2e-product.mjs";
import {
  advancedCases,
  regressionBatches,
  selectWindowsE2ECases,
} from "./windows-e2e-result.mjs";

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
  "settings",
  "explorer",
  "task-manager",
  "guard-focus",
  "guard-recipient",
  "guard-release",
];
function options(args) {
  const [mode, ...rest] = args;
  if (runModes.has(mode) && rest.length === 0) return { mode };
  const repeat = rest.at(-1) === "--repeat=2" ? 2 : 1;
  if (repeat === 2) rest.pop();
  if (
    mode === "--shell-consented" &&
    rest[0] === "--winapp" &&
    rest[1] &&
    rest.length <= 3
  ) {
    const routes = rest[2]?.startsWith("--case=")
      ? rest[2].slice(7).split(",")
      : rest.length === 2
        ? menuRoutes
        : [];
    if (routes.length && routes.every((route) => shellRoutes.includes(route)))
      return { mode, winapp: resolve(rest[1]), routes, repeat };
  }
  if (mode === "--run-consented" && rest.length >= 4 && rest.length <= 5) {
    const [option, path, cliOption, cliPath, selection] = rest;
    const selectedCases =
      selection === "--advanced"
        ? Object.keys(advancedCases)
        : selection?.startsWith("--case=")
          ? selectWindowsE2ECases(selection.slice(7))
          : null;
    if (
      option === "--package-dir" &&
      path &&
      cliOption === "--winapp" &&
      cliPath &&
      (selection === undefined ||
        selection === "--extended" ||
        selection === "--regression" ||
        selectedCases)
    )
      return {
        mode,
        packageDir: resolve(path, "win-unpacked"),
        winapp: resolve(cliPath),
        extended: selection === "--extended",
        regression: selection === "--regression",
        selectedCases,
        repeat,
      };
  }
  throw new ValidationFailure(
    "consent-or-required-arguments-missing",
    "unavailable",
  );
}

function requiresOwnProcess(name) {
  return name === "taskbar-cold" || name.startsWith("chrome-");
}
function batches(config) {
  const selection = config.regression
    ? config.displayCases
    : config.selectedCases;
  if (!selection) return [null];
  const groups = [];
  for (const action of selection) {
    const previous = groups.at(-1);
    if (
      !previous ||
      previous.length >= 5 ||
      requiresOwnProcess(action) ||
      requiresOwnProcess(previous[0])
    )
      groups.push([action]);
    else previous.push(action);
  }
  return config.regression ? [...regressionBatches, ...groups] : groups;
}

async function runTrials(desktop, config, work, report, ready) {
  const groups = batches(config);
  const single = groups.length === 1 && config.repeat === 1;
  for (const [batch, selectedCases] of groups.entries()) {
    for (let iteration = 1; iteration <= config.repeat; iteration++) {
      await ready();
      const result = { batch: batch + 1, iteration, trials: [] };
      if (!single) (report.runs ??= []).push(result);
      const reason = await runBuild(
        { ...desktop, selectedCases, grant: ready },
        {
          normalBuild: desktop.normalBuild,
          data: join(work, `data-${desktop.normalBuild}-${batch}-${iteration}`),
          report: single ? report : result,
        },
      );
      if (reason)
        throw new ValidationFailure(
          reason,
          reason === "selected-case-unavailable" ? "unavailable" : "failed",
        );
    }
  }
}

async function runPackage(driverPath, config, work, report, ready) {
  const { app, helper, normalHelper, testHelper, identity } =
    await preparePackage(config.packageDir, work, signal);
  report.build = identity;
  for (const normalBuild of [false, true]) {
    await rm(helper, { recursive: true });
    if (normalBuild) await rename(normalHelper, helper);
    else await cp(testHelper, helper, { recursive: true });
    const key = normalBuild ? "normal" : "test";
    const desktop = {
      driverPath,
      app,
      winapp: config.winapp,
      observer: join(helper, "WindowObserver.exe"),
      signal,
      extended: config.extended,
      displayCases: config.displayCases,
      normalBuild,
    };
    report[key] =
      batches(config).length === 1 && config.repeat === 1
        ? { trials: [] }
        : { runs: [] };
    await runTrials(desktop, config, work, report[key], ready);
  }
}

async function withStandby(config, report, run) {
  const driver = new DesktopDriver({ ...config, standby: true }, process.env);
  let failure;
  try {
    await driver.expect("awaiting-activation");
    report.displays = await driver.expect("standing-by", "activate");
    await run((pid) =>
      driver.expect("standing-by", pid ? `grant-${pid}` : "check"),
    );
  } catch (error) {
    failure = error;
  } finally {
    try {
      if (!config.signal.aborted) await driver.expect("restored", "restore");
    } catch (error) {
      failure ??= error;
    }
    report.standby = await driver.close();
  }
  if (failure) throw failure;
  if (report.standby.code !== 0)
    throw new ValidationFailure("standby-cleanup-unconfirmed");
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

async function runDesktop(driverPath, config, work, report) {
  const { mode, winapp, routes, repeat } = config;
  const desk = { driverPath, signal, winapp };
  await withStandby(desk, report, async (ready) => {
    await preflight(driverPath, signal, true);
    if (mode === "--run-consented")
      return runPackage(
        driverPath,
        { ...config, displayCases: report.displays.available },
        work,
        report,
        ready,
      );
    report.runs = [];
    for (const route of routes) {
      for (let iteration = 1; iteration <= repeat; iteration++) {
        await ready();
        const result = { route, iteration };
        report.runs.push(result);
        await runShell({ ...desk, grant: ready }, route, result);
        result.passed = true;
      }
    }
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
