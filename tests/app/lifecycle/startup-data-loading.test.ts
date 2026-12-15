import assert from "node:assert/strict";
import { join, resolve } from "node:path";
import { test, mock } from "node:test";
import { startupMode } from "../../../src/main/startup-mode.ts";

function mockStartupDataEnvironment() {
  const created: string[] = [],
    selected: string[] = [],
    exits: number[] = [];
  let contents: string[] = [];
  let temporary = 0;
  const aliases = new Map<string, string>();
  const app = {
    isPackaged: true,
    getPath: (name: string) => (name === "userData" ? "normal-data" : "temp"),
    getAppPath: () => "application",
    getName: () => "fixture-app",
    setPath: (_name: string, data: string) => selected.push(data),
    exit: (code: number) => exits.push(code),
  };
  mock.module("electron", { namedExports: { app } });
  mock.module("node:fs", {
    namedExports: {
      mkdirSync: (path: string) => created.push(path),
      mkdtempSync: () => `isolated-${++temporary}`,
      readdirSync: () => contents,
      existsSync: (path: string) => aliases.has(path),
      realpathSync: (path: string) => aliases.get(path) ?? path,
    },
  });
  return {
    app,
    created,
    selected,
    exits,
    aliases,
    readTemporaryCount: () => temporary,
    setContents: (files: string[]) => {
      contents = files;
    },
  };
}

type StartupEnvironment = ReturnType<typeof mockStartupDataEnvironment>;
type ConfigureStartupData =
  typeof import("../../../src/main/startup-data.ts").configureStartupData;

function verifyNaturalIsolation(
  { app, selected, setContents }: StartupEnvironment,
  configureStartupData: ConfigureStartupData,
) {
  for (const flag of [
    "--final-natural-acceptance",
    "--w01-natural-acceptance",
    "--w08-natural-acceptance",
    "--w12-natural-acceptance",
  ]) {
    const mode = startupMode([flag]);
    assert.throws(() => configureStartupData(mode), /requires packaged app/);
    app.isPackaged = true;
    assert.throws(
      () => configureStartupData(mode),
      /new empty isolated directory/,
    );
    process.env.COACH_TEST_DATA_DIR = "empty-natural";
    setContents(["existing-data"]);
    assert.throws(
      () => configureStartupData(mode),
      /new empty isolated directory/,
    );
    setContents([]);
    assert.throws(
      () => configureStartupData(startupMode([flag, "--coach-smoke"])),
      /new empty isolated directory/,
    );
    configureStartupData(mode);
    assert.equal(selected.at(-1), "empty-natural");
    app.isPackaged = false;
    assert.throws(() => configureStartupData(mode), /requires packaged app/);
    delete process.env.COACH_TEST_DATA_DIR;
  }
}

function verifyNotificationIsolation(
  { app, selected, aliases, setContents }: StartupEnvironment,
  configureStartupData: ConfigureStartupData,
) {
  app.isPackaged = true;
  const probe = startupMode([
    "--os-notification-acceptance",
    "--isolated-notification-probe",
  ]);
  const nonce = "1".repeat(32);
  const directory = resolve(`notice-${nonce}`, "data");
  const alias = resolve("probe-data-alias");
  process.env.COACH_TEST_DATA_DIR = directory;
  process.env.COACH_E2E_NOTIFICATION_ID = "local.window-shortcut-coach";
  const expectRejected = () =>
    assert.throws(() => configureStartupData(probe), /new isolated directory/);
  expectRejected();
  process.env.COACH_E2E_NOTIFICATION_ID = `local.shortcut-expert-e2e.${nonce}`;
  delete process.env.COACH_TEST_DATA_DIR;
  expectRejected();
  process.env.COACH_TEST_DATA_DIR = join(`notice-${nonce}`, "data");
  expectRejected();
  process.env.COACH_TEST_DATA_DIR = directory;
  setContents(["existing-data"]);
  expectRejected();
  setContents([]);
  process.env.COACH_TEST_DATA_DIR = resolve("elsewhere", "data");
  expectRejected();
  process.env.COACH_TEST_DATA_DIR = resolve(`notice-${nonce}`, "existing");
  expectRejected();
  process.env.COACH_TEST_DATA_DIR = alias;
  aliases.set(alias, directory);
  aliases.set("normal-data", directory);
  expectRejected();
  aliases.delete("normal-data");
  process.env.COACH_TEST_DATA_DIR = directory;
  configureStartupData(probe);
  assert.equal(selected.at(-1), directory);
}

void test("bootstrap preserves normal storage and requires isolated packaged natural acceptance", async () => {
  const previous = process.env.COACH_TEST_DATA_DIR;
  const previousId = process.env.COACH_E2E_NOTIFICATION_ID;
  const environment = mockStartupDataEnvironment();
  const { app, created, selected, exits, readTemporaryCount } = environment;
  const { configureStartupData } =
    await import("../../../src/main/startup-data.ts");
  try {
    process.env.COACH_TEST_DATA_DIR = "test-override";
    configureStartupData(startupMode([]));
    assert.equal(
      selected.at(-1),
      "normal-data",
      "normal launch ignores the fixture override",
    );
    assert.equal(readTemporaryCount(), 0);
    app.isPackaged = false;
    configureStartupData(startupMode([]));
    assert.equal(selected.at(-1), join("application", ".tools", "coach-data"));
    configureStartupData(startupMode(["--coach-smoke"]));
    assert.equal(selected.at(-1), "test-override");
    delete process.env.COACH_TEST_DATA_DIR;
    configureStartupData(startupMode(["--storage-smoke"]));
    configureStartupData(startupMode(["--storage-smoke"]));
    assert.deepEqual(selected.slice(-2), ["isolated-1", "isolated-2"]);
    verifyNaturalIsolation(environment, configureStartupData);
    configureStartupData(startupMode(["--os-notification-acceptance"]));
    assert.deepEqual(
      exits,
      [1],
      "OS acceptance still rejects a non-installed build",
    );
    assert.ok(created.includes("empty-natural"));

    verifyNotificationIsolation(environment, configureStartupData);
  } finally {
    if (previous === undefined) delete process.env.COACH_TEST_DATA_DIR;
    else process.env.COACH_TEST_DATA_DIR = previous;
    if (previousId === undefined) delete process.env.COACH_E2E_NOTIFICATION_ID;
    else process.env.COACH_E2E_NOTIFICATION_ID = previousId;
    mock.restoreAll();
  }
});
