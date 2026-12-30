import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { resolve, join } from "node:path";
import { parseArgs } from "node:util";
import { developmentEnvironment } from "../dev/dev-environment.mjs";
import { smokeSucceeded, smokeFailureSummary } from "./smoke-result.mjs";

const fixtureNames = [
  "storage",
  "comparison",
  "migration",
  "settings",
  "activation",
];
const { values } = parseArgs({
  options: {
    packaged: { type: "boolean" },
    "package-dir": { type: "string", default: "release" },
    smoke: { type: "boolean" },
    "fixture-e2e": { type: "boolean" },
    ...Object.fromEntries(
      fixtureNames.map((name) => [name, { type: "boolean" }]),
    ),
  },
});
const packaged = values.packaged;
const packageDir = values["package-dir"];
if (!packageDir) throw new Error("--package-dir needs a folder");
const selected = fixtureNames.filter((name) => values[name]);
if (selected.length > 1)
  throw new Error("Select one isolated fixture at a time");
const all = values["fixture-e2e"];
if (values.smoke && (all || selected.length))
  throw new Error("Smoke and Fixture E2E require separate runs");
const plan = selected.length ? selected : all ? fixtureNames : ["smoke"];
// Electron can install its binary during module loading, before the app is spawned.
const environment = developmentEnvironment();
Object.assign(process.env, environment);
const executable = packaged
  ? resolve(packageDir, "win-unpacked/Shortcut Expert.exe")
  : (await import("electron")).default;
for (const suite of plan) {
  console.log("Electron", packaged ? "packaged" : "build", suite);
  runSuite(suite);
}

function suiteOptions(suite) {
  const options = [
    suite === "migration"
      ? "--migration-smoke"
      : suite === "smoke"
        ? "--coach-smoke"
        : "--storage-smoke",
  ];
  if (suite === "activation") options.push("--activation-smoke");
  if (suite === "settings") options.push("--settings-smoke");
  if (suite === "comparison") options.push("--comparison-smoke");
  return options;
}

function seedFixture(suite) {
  mkdirSync(resolve(".tools/tests"), { recursive: true });
  environment.COACH_TEST_DATA_DIR = mkdtempSync(
    join(resolve(".tools/tests"), "coach-"),
  );
  if (!packaged && process.env.COACH_FIXTURE_COVERAGE)
    environment.NODE_V8_COVERAGE = resolve(process.env.COACH_FIXTURE_COVERAGE);
  delete environment.ELECTRON_RUN_AS_NODE;
  delete environment.ELECTRON_RENDERER_URL;
  if (suite === "migration") {
    writeFileSync(
      join(environment.COACH_TEST_DATA_DIR, "counts.json"),
      '  {"schemaVersion":1,"days":{"2020-01-02":{"W03":{"mouse":7,"key":5},"W09":{"mouse":100,"key":100}}}}\n',
    );
    writeFileSync(
      join(environment.COACH_TEST_DATA_DIR, "settings.json"),
      '{"schemaVersion":1,"muted":["W03","W09"],"opened":true}',
    );
  }
  if (suite === "activation")
    writeFileSync(
      join(environment.COACH_TEST_DATA_DIR, "settings.json"),
      '{"schemaVersion":1,"muted":[],"opened":true}',
    );
  if (suite === "comparison") seedComparison();
}

function seedComparison() {
  const today = new Date();
  const day = (offset) => {
    const date = new Date(today);
    date.setDate(date.getDate() - offset);
    return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, "0")}-${String(date.getDate()).padStart(2, "0")}`;
  };
  writeFileSync(
    join(environment.COACH_TEST_DATA_DIR, "counts.json"),
    JSON.stringify({
      schemaVersion: 1,
      days: {
        [day(0)]: {
          W02: { mouse: 0, key: 2 },
          W06: { mouse: 1, key: 0 },
          W11: { mouse: 1, key: 3 },
        },
        [day(7)]: {
          W04: { mouse: 2, key: 0 },
          W07: { mouse: 1, key: 0 },
          W11: { mouse: 1, key: 1 },
        },
      },
    }),
  );
}

function bootSequence(suite) {
  if (suite === "migration") return [[], []];
  if (suite !== "activation") return [[]];
  const stopped = "--activation-stopped-smoke";
  const login = "--login-startup-smoke";
  return [
    [],
    [stopped],
    [stopped, login],
    [login],
    ["--activation-failure-smoke"],
  ];
}

function runSuite(suite) {
  seedFixture(suite);
  const options = suiteOptions(suite);
  const args = packaged ? options : [resolve("."), ...options];
  for (const [boot, extra] of bootSequence(suite).entries()) {
    const bootArgs = [...args, ...extra];
    const result = spawnSync(executable, bootArgs, {
      // STARTUPINFO's hidden show state overrides the first ShowWindow on Windows.
      // Activation checks must observe the app's actual initial display request.
      encoding: "utf8",
      windowsHide: suite !== "activation",
      timeout: 30_000,
      maxBuffer: 65_536,
      env: environment,
    });
    if (result.stdout) process.stdout.write(result.stdout);
    if (result.error) console.error(result.error.message);
    const success = smokeSucceeded(result);
    if (!success && result.stderr) process.stderr.write(result.stderr);
    if (!success) {
      console.error(smokeFailureSummary(result, options.join(" "), boot + 1));
      process.exit(1);
    }
  }
}
