import { cp, mkdir, mkdtemp, rename, rm, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import {
  build,
  buildTestHelper,
  preflight,
  preparePackage,
  verifyDriverInput,
  winAppVersion,
} from "./windows-e2e-build.mjs";
import { ValidationFailure } from "./windows-e2e-driver.mjs";
import { runBuild } from "./windows-e2e-product.mjs";
import { advancedCases, selectWindowsE2ECases } from "./windows-e2e-result.mjs";

const interruption = new AbortController();
const { signal } = interruption;
const interrupt = () => interruption.abort();
const root = resolve(".tools/validation/windows-e2e");

function options([mode, option, path, cliOption, cliPath, ...rest]) {
  if (
    option === undefined &&
    ["--check", "--check-input-consented", "--compile-only"].includes(mode)
  )
    return { mode };
  if (mode === "--run-consented" && option === "--package-dir") {
    const [selection] = rest;
    const selectedCases =
      selection === "--advanced"
        ? Object.keys(advancedCases)
        : selection?.startsWith("--case=")
          ? selectWindowsE2ECases(selection.slice(7))
          : null;
    if (
      path &&
      cliOption === "--winapp" &&
      cliPath &&
      (rest.length === 0 ||
        (rest.length === 1 && (selection === "--extended" || selectedCases)))
    )
      return {
        mode,
        packageDir: resolve(path, "win-unpacked"),
        winapp: resolve(cliPath),
        extended: selection === "--extended",
        selectedCases,
      };
  }
  throw new ValidationFailure(
    "consent-or-required-arguments-missing",
    "unavailable",
  );
}

async function runPackage(
  driverPath,
  { packageDir, winapp, extended, selectedCases },
  work,
  report,
) {
  const { app, helper, normalHelper, testHelper, identity } =
    await preparePackage(packageDir, work, signal);
  report.build = identity;
  await rm(helper, { recursive: true });
  await cp(testHelper, helper, { recursive: true });
  const desktop = {
    driverPath,
    app,
    winapp,
    observer: join(helper, "WindowObserver.exe"),
    signal,
    extended,
    selectedCases,
  };
  report.test = { trials: [] };
  const testReason = await runBuild(desktop, {
    normalBuild: false,
    data: join(work, "test-data"),
    report: report.test,
  });
  await rm(helper, { recursive: true });
  await rename(normalHelper, helper);
  report.normal = { trials: [] };
  const normalReason = await runBuild(desktop, {
    normalBuild: true,
    data: join(work, "normal-data"),
    report: report.normal,
  });
  const reason = testReason ?? normalReason;
  if (reason) throw new ValidationFailure(reason);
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

async function run(report, work, config) {
  const { mode, packageDir, winapp } = config;
  const driver = await build(work, "driver", signal);
  if (mode === "--compile-only") {
    await verifyDriverInput(driver.executable, signal);
    await buildTestHelper(work, signal);
    return;
  }
  await preflight(
    driver.executable,
    signal,
    mode === "--check-input-consented" || Boolean(packageDir),
  );
  if (packageDir) {
    report.winappVersion = await winAppVersion(winapp, signal);
    await runPackage(driver.executable, config, work, report);
  }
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

const report = { schema: 2, status: "passed" };
let reportFile;
process.on("SIGINT", interrupt);
process.on("SIGTERM", interrupt);
try {
  const config = options(process.argv.slice(2));
  report.mode = config.mode;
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
