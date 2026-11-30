import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { mkdtemp, writeFile, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import * as path from "node:path";
import { test, mock, type TestContext } from "node:test";
import { localDate } from "../../../src/core/dates.ts";
import type { registerCoachIpc } from "../../../src/main/coach-ipc.ts";
import {
  loginItemName,
  loginItemArgs,
} from "../../../src/main/login-startup.ts";
import { SqliteRepository } from "../../../src/main/sqlite-repository.ts";
import { startupMode } from "../../../src/main/startup-mode.ts";
import type { ObserverCandidate, Snapshot } from "../../../src/shared/coach.ts";
import { v2Fixture } from "../../support/fixtures.ts";
import { candidateFixture } from "../../support/fixtures.ts";

test("normal composition migrates without pruning, records via SQLite IPC, recovers stopped and closes the writer", async (t) => {
  const root = await mkdtemp(path.join(tmpdir(), "coach-composition-"));
  useResourcesPath(t, root);
  const source =
    ' {"schemaVersion":1,"days":{"2020-01-02":{"W03":{"mouse":7,"key":5}}}}\n';
  await writeFile(path.join(root, "counts.json"), source);
  mockStorageWorkerPath();
  const harness = mockCoachRuntime(root);
  const { runCoach } = await import("../../../src/main/coach-app.ts");
  t.after(async () => {
    if (harness.api && !harness.quits) await harness.api.command("quit");
    await rm(root, { recursive: true, force: true });
    Reflect.deleteProperty(globalThis, "__dirname");
  });
  await runCoach(async () => {}, startupMode([]));
  await checkInitialRecording(harness);
  await checkStartupRefresh(harness);
  await checkRecoveryWhileStopped(harness.api);
  await harness.api.command("quit");
  assert.equal(harness.quits, 1);
  await checkReopenedRecords(root, source);
});

function useResourcesPath(t: TestContext, root: string) {
  const resourcesPath = Object.getOwnPropertyDescriptor(
    process,
    "resourcesPath",
  );
  Object.defineProperty(process, "resourcesPath", {
    configurable: true,
    value: root,
  });
  t.after(() => {
    if (resourcesPath)
      Object.defineProperty(process, "resourcesPath", resourcesPath);
    else Reflect.deleteProperty(process, "resourcesPath");
  });
}

function mockStorageWorkerPath() {
  // Only OS/UI boundaries are fake. Composition, Core, selection and Worker are real.
  Object.assign(globalThis, { __dirname: path.resolve("src/main") });
  mock.module("node:path", {
    namedExports: {
      ...path,
      join: (...parts: string[]) =>
        parts.at(-1) === "storage-worker.cjs"
          ? path.resolve("src/main/storage-worker.ts")
          : path.join(...parts),
    },
  });
}

type Requests = Required<Parameters<typeof registerCoachIpc>[1]>;

function mockCoachRuntime(root: string) {
  const harness = {
    api: undefined! as Requests,
    deliver: undefined! as (candidate: ObserverCandidate) => void,
    generation: 0,
    quits: 0,
    notices: 0,
    startupEnabled: false,
    published: undefined as Snapshot | undefined,
    window: new EventEmitter(),
  };
  mockElectron(root, harness);
  mockCoachModules(harness);
  mockExternalEffects(harness);
  return harness;
}

type Harness = ReturnType<typeof mockCoachRuntime>;

function mockElectron(root: string, harness: Harness) {
  const app = Object.assign(new EventEmitter(), {
    isPackaged: true,
    getPath: () => root,
    quit: () => {
      harness.quits++;
      app.emit("will-quit");
    },
    getLoginItemSettings: () => ({
      openAtLogin: false,
      launchItems: [
        {
          name: loginItemName,
          scope: "user",
          enabled: harness.startupEnabled,
          path: process.execPath,
          args: loginItemArgs,
        },
      ],
    }),
    setLoginItemSettings: (value: { openAtLogin: boolean }) => {
      harness.startupEnabled = value.openAtLogin;
    },
  });
  mock.module("electron", {
    namedExports: {
      app,
      dialog: { showMessageBox: () => assert.fail("unexpected dialog") },
      Menu: { buildFromTemplate: (value: unknown) => value },
      nativeImage: { createFromPath: () => ({ isEmpty: () => false }) },
      screen: new EventEmitter(),
      powerMonitor: new EventEmitter(),
      Tray: class {
        on() {}
        setToolTip() {}
        setContextMenu() {}
        destroy() {}
      },
    },
  });
}

function mockCoachModules(harness: Harness) {
  mock.module("../../../src/main/coach-window.ts", {
    namedExports: {
      CoachWindow: class {
        current = harness.window;
        show() {}
        publish(value: Snapshot) {
          harness.published = value;
        }
        command() {}
        resumeBounds() {}
        correctBounds() {}
        withWindowState(value: Snapshot) {
          return value;
        }
        async flush() {}
        async create() {
          return harness.window;
        }
      },
    },
  });
  mock.module("../../../src/main/coach-ipc.ts", {
    namedExports: {
      registerCoachIpc: (_window: unknown, requests: Requests) => {
        harness.api = requests;
      },
    },
  });
  mock.module("../../../src/main/observer.ts", {
    namedExports: {
      ObserverClient: class {
        constructor(
          candidate: Harness["deliver"],
          _fault: unknown,
          fixture: boolean,
        ) {
          assert.equal(fixture, false);
          harness.deliver = candidate;
        }
        async start() {
          return ++harness.generation;
        }
        async stop() {}
        async shutdown() {}
      },
    },
  });
}

function mockExternalEffects(harness: Harness) {
  mock.module("../../../src/main/standard-notification.ts", {
    namedExports: {
      StandardNotifications: class {
        async show() {
          harness.notices++;
          return true;
        }
        dispose() {}
      },
    },
  });
  mock.module("../../../src/main/validation-runtime.ts", {
    namedExports: {
      ValidationRuntime: class {
        constructor() {
          assert.fail("normal startup must not load fixtures");
        }
      },
    },
  });
}

async function checkInitialRecording(harness: Harness) {
  const { api } = harness;
  assert.equal((await api.getSnapshot()).observing, true);
  assert.deepEqual(
    (await api.getRecords("2020-01-02", "2020-01-02")).counts["2020-01-02"],
    { W03: { mouse: 7, key: 5 } },
  );
  harness.deliver(
    v2Fixture(
      candidateFixture({
        date: localDate(),
        origin: "mouse",
        generation: harness.generation,
      }),
    ),
  );
  assert.equal((await api.getSnapshot()).counts[localDate()]?.W03?.mouse, 1);
  assert.equal(
    harness.notices,
    1,
    "one committed operation requests one standard notification",
  );
  assert.ok((await api.getLearning()).revision > 0);
  assert.ok((await api.getRecordSummary()).revision > 0);
}

async function checkStartupRefresh(harness: Harness) {
  const { api } = harness;
  await api.command("stop");
  harness.startupEnabled = true;
  harness.window.emit("focus");
  assert.equal(
    harness.published?.loginStartup?.enabled,
    true,
    "OS state refreshes on window focus while measurement is stopped",
  );
  assert.equal((await api.getSnapshot()).loginStartup?.enabled, true);
  assert.equal(
    (await api.setLearningState("W03", "mastered")).loginStartup?.enabled,
    true,
  );
  harness.startupEnabled = false;
  harness.window.emit("focus");
  assert.equal(harness.published?.loginStartup?.enabled, false);
}

async function checkRecoveryWhileStopped(api: Requests) {
  const query = mock.method(SqliteRepository.prototype, "query", async () => {
    throw new Error("fixture unreadable");
  });
  await assert.rejects(api.getRecords(localDate(), localDate()));
  assert.equal((await api.getSnapshot()).canRetrySave, true);
  query.mock.restore();
  const recovered = await api.command("retry-save");
  assert.equal(recovered.error, null);
  assert.equal(recovered.observing, false);
  await api.command("start");
  assert.equal((await api.getSnapshot()).observing, true);
}

async function checkReopenedRecords(root: string, source: string) {
  const reopened = new SqliteRepository(
    root,
    path.resolve("src/main/storage-worker.ts"),
  );
  try {
    await reopened.load(localDate());
    assert.equal(
      (await reopened.load(localDate())).settings.recordingEnabled,
      true,
      "explicit resume survives process restart",
    );
    assert.equal(
      (await reopened.query(localDate(), localDate())).counts[localDate()]?.W03
        ?.mouse,
      1,
    );
    assert.equal(
      (await reopened.query("2020-01-02", "2020-01-02")).counts["2020-01-02"]
        ?.W03?.mouse,
      7,
    );
    assert.equal(
      await readFile(path.join(root, "counts.json"), "utf8"),
      source,
      "legacy source stays byte-identical",
    );
  } finally {
    await reopened.close();
  }
}
