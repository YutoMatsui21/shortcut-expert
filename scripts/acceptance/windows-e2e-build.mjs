import { execFile } from "node:child_process";
import { createHash } from "node:crypto";
import { cp, readFile, realpath, rm } from "node:fs/promises";
import { join, relative } from "node:path";
import { promisify } from "node:util";
import { dotnet, dotnetEnvironment } from "../dev/dotnet.mjs";
import { ValidationFailure, driverFailure } from "./windows-e2e-driver.mjs";
import { fixtureTaskbarSlot } from "./windows-e2e-result.mjs";

const exec = promisify(execFile);
const admissionCheck = ["--e2e-input-self-test"];

const sources = {
  driver: {
    project: "validation/windows-e2e/WindowsE2E.csproj",
    flags: [],
    entry: "WindowsE2E.exe",
  },
  helper: {
    project: "native-helper/WindowObserver.csproj",
    flags: ["-p:WindowsE2E=true"],
    entry: "WindowObserver.exe",
  },
  normal: {
    project: "native-helper/WindowObserver.csproj",
    flags: ["-p:WindowsE2E=false"],
    entry: "WindowObserver.exe",
  },
};

export async function build(work, variant, signal) {
  const { project, flags, entry } = sources[variant];
  const folder = join(work, variant);
  const args = [
    "publish",
    project,
    "-c",
    "Release",
    "-r",
    "win-x64",
    "--self-contained",
    "true",
    "--artifacts-path",
    join(work, variant + "-build"),
    "-o",
    folder,
    ...flags,
  ];
  try {
    await exec(dotnet, args, {
      env: dotnetEnvironment,
      windowsHide: true,
      signal,
      timeout: 180_000,
    });
  } catch {
    throw new ValidationFailure(variant + "-build-failed", "unavailable");
  }
  return { folder, executable: join(folder, entry) };
}

async function exitCode(executable, args, signal) {
  try {
    const { stdout } = await exec(executable, args, {
      windowsHide: true,
      signal,
      timeout: 5000,
    });
    return { code: 0, stdout };
  } catch (error) {
    return { code: error.code, stdout: error.stdout };
  }
}

export async function winAppVersion(executable, signal) {
  try {
    const { stdout } = await exec(executable, ["--version"], {
      env: { ...process.env, WINAPP_CLI_TELEMETRY_OPTOUT: "1" },
      windowsHide: true,
      timeout: 15_000,
      signal,
    });
    const version = stdout
      .split(/\r?\n/)
      .map((line) => line.trim())
      .find((line) => /^\d+\.\d+\.\d+(?:-[\w.-]+)?$/.test(line));
    if (version) return version;
  } catch {
    // Report a bounded reason without copying arbitrary CLI output into the results.
  }
  throw new ValidationFailure("winapp-unavailable", "unavailable");
}

export async function winAppTaskbarSlot(
  executable,
  { taskbar, appId, pointer, empty },
  signal,
) {
  try {
    const { stdout } = await exec(
      executable,
      ["ui", "inspect", "-w", String(taskbar), "--depth", "12", "--json"],
      {
        env: { ...process.env, WINAPP_CLI_TELEMETRY_OPTOUT: "1" },
        windowsHide: true,
        timeout: 4000,
        signal,
      },
    );
    const { windows } = JSON.parse(stdout);
    const window = windows.find(({ hwnd }) => Number(hwnd) === taskbar);
    return fixtureTaskbarSlot(window?.elements, appId, pointer, empty);
  } catch {
    signal.throwIfAborted();
    return 0;
  }
}

export async function observerTaskbarSlot(
  executable,
  { taskbar, appId, empty },
  signal,
) {
  try {
    const request = exec(
      executable,
      ["--taskbar-worker", String(process.pid)],
      {
        windowsHide: true,
        timeout: 4000,
        signal,
      },
    );
    request.child.stdin.on("error", () => {});
    request.child.stdin.end("snapshot\n");
    const { stdout } = await request;
    const { Root, Items, Error: error } = JSON.parse(stdout);
    if (error || Root !== taskbar) return 0;
    if (empty) return Items.length > 0 && Items.length < 10 ? 10 : 0;
    return (
      Items.findIndex(
        ({ Id }) => Id.slice(6).trim().toLowerCase() === appId.toLowerCase(),
      ) + 1
    );
  } catch {
    signal.throwIfAborted();
    return 0;
  }
}

export async function preflight(driver, signal, checkInput, report) {
  await verifyDriverInput(driver, signal);
  const args = [checkInput ? "--check-input-consented" : "--check"];
  if (checkInput && report) args.push("--routes");
  const result = await exitCode(driver, args, signal);
  checkReadiness(result, report);
}

function readDriverStatus(stdout) {
  let message;
  try {
    message = JSON.parse(stdout);
  } catch {
    throw new ValidationFailure("driver-start-unavailable", "unavailable");
  }
  if (typeof message?.state !== "string")
    throw new ValidationFailure("driver-start-unavailable", "unavailable");
  return message;
}

export function checkReadiness({ code, stdout }, report) {
  const { state, data } = readDriverStatus(stdout);
  if (report && data?.displays) {
    report.displays = data.displays;
    report.blockedTools = data.blockedTools;
  }
  if (state !== "ready") throw driverFailure(state, data);
  if (code !== 0)
    throw new ValidationFailure("driver-start-unavailable", "unavailable");
}

export async function verifyDriverInput(driver, signal) {
  const result = await exitCode(driver, ["--input-self-test"], signal);
  if (result.code !== 0)
    throw new ValidationFailure("driver-input-self-test-failed");
}

async function verifyHelper(executable, expected, signal) {
  const { code } = await exitCode(executable, admissionCheck, signal);
  if (code !== expected)
    throw new ValidationFailure("helper-build-isolation-check-failed");
}

export async function buildTestHelper(work, signal) {
  const helper = await build(work, "helper", signal);
  await verifyHelper(helper.executable, 0, signal);
  const unscoped = await exitCode(helper.executable, ["--observe"], signal);
  if (unscoped.code !== 2)
    throw new ValidationFailure("unscoped-test-helper-allowed");
  return helper.folder;
}

async function buildNormalHelper(work, signal) {
  const helper = await build(work, "normal", signal);
  await verifyHelper(helper.executable, 2, signal);
  return helper.folder;
}

function hash(content) {
  return createHash("sha256").update(content).digest("hex");
}

async function helperHash(folder) {
  return hash(await readFile(join(folder, "WindowObserver.dll")));
}

// Both published helpers stay read-only for the whole run. Never let a
// leftover test file become part of the normal build or accept a changed DLL.
export async function stageHelper(files, normalBuild) {
  const { helper, normalHelper, testHelper, identity } = files;
  const expected = normalBuild
    ? identity.normalHelperSha256
    : identity.testHelperSha256;
  await rm(helper, { recursive: true, maxRetries: 3, retryDelay: 250 });
  await cp(normalBuild ? normalHelper : testHelper, helper, {
    recursive: true,
  });
  if ((await helperHash(helper)) !== expected)
    throw new ValidationFailure("helper-copy-mismatch");
}

export async function preparePackage(packageDir, work, signal) {
  const copy = join(work, "app");
  await cp(packageDir, copy, { recursive: true });
  const actualWork = await realpath(work);
  await verifyPackagePath(actualWork, "app/resources/native-helper");
  await verifyPackagePath(
    actualWork,
    "app/resources/native-helper/WindowObserver.exe",
  );
  await verifyPackagePath(
    actualWork,
    "app/resources/native-helper/WindowObserver.dll",
  );
  await verifyPackagePath(actualWork, "app/resources/app.asar");
  await verifyPackagePath(actualWork, "app/Shortcut Expert.exe");
  const appContent = await readFile(join(copy, "resources/app.asar"));
  if (!appContent.includes(Buffer.from("--isolated-automation")))
    throw new ValidationFailure(
      "current-development-package-required",
      "unavailable",
    );
  const helper = join(copy, "resources/native-helper");
  await verifyHelper(join(helper, "WindowObserver.exe"), 2, signal);
  const packageHelperSha256 = await helperHash(helper);
  const normalHelper = await buildNormalHelper(work, signal);
  const testHelper = await buildTestHelper(work, signal);
  const identity = {
    appSha256: hash(appContent),
    packageHelperSha256,
    normalHelperSha256: await helperHash(normalHelper),
    testHelperSha256: await helperHash(testHelper),
  };
  return {
    app: join(copy, "Shortcut Expert.exe"),
    helper,
    normalHelper,
    testHelper,
    identity,
  };
}

async function verifyPackagePath(work, path) {
  const expected = join(work, path);
  if (relative(expected, await realpath(expected)))
    throw new ValidationFailure("linked-package-path", "unavailable");
}
