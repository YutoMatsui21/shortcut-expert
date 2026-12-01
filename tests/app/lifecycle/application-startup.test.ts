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
import type { RecordMutation } from "../../../src/shared/storage.ts";
import { deferred, v2Fixture } from "../../support/fixtures.ts";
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
  await checkSleepWithPendingRecord(harness);
  await checkSleepWithNotificationsPaused(harness);
  await checkSleepDuringStartup(harness);
  await checkStopWhileWaitingForResume(harness, true);
  await checkStopWhileWaitingForResume(harness, false);
  await checkStopDuringSleep(harness);
  await checkSleepWithSaveFailure(harness);
  await checkSleepWithObserverFailure(harness);
  await checkStartupRefresh(harness);
  await checkRecoveryWhileStopped(harness.api);
  const generation = harness.generation;
  harness.power.emit("suspend");
  harness.power.emit("resume");
  await harness.api.command("quit");
  assert.equal(harness.quits, 1);
  assert.equal(
    harness.generation,
    generation,
    "queued wake does not start while quitting",
  );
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
    fault: undefined! as () => void,
    generation: 0,
    quits: 0,
    notices: 0,
    start: async () => {},
    shutdown: async () => {},
    power: new EventEmitter(),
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
      powerMonitor: harness.power,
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
          fault: Harness["fault"],
          fixture: boolean,
        ) {
          assert.equal(fixture, false);
          harness.deliver = candidate;
          harness.fault = fault;
        }
        async start() {
          await harness.start();
          return ++harness.generation;
        }
        async stop() {}
        async shutdown() {
          await harness.shutdown();
        }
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

function mouseSample(generation: number, sequence = 1) {
  const candidate = v2Fixture(
    candidateFixture({ date: localDate(), origin: "mouse", generation }),
  );
  return { ...candidate, sequence, transaction: sequence };
}

async function settledSnapshot(harness: Harness) {
  await harness.api.getLearning();
  return harness.api.getSnapshot();
}

async function checkSleepWithPendingRecord(harness: Harness) {
  const generation = harness.generation;
  const before = await harness.api.getSnapshot();
  const notices = harness.notices;
  const entered = deferred<void>();
  const release = deferred<void>();
  const commit = mock.method(
    SqliteRepository.prototype,
    "commit",
    async function (this: SqliteRepository, value: RecordMutation) {
      entered.resolve();
      await release.promise;
      await this.commit(value);
    },
    { times: 1 },
  );
  try {
    harness.deliver(mouseSample(generation, 2));
    await entered.promise;
    harness.power.emit("suspend");
    assert.equal(harness.published?.observing, false);
    assert.equal(harness.published?.resumingAfterSleep, true);
    assert.equal(harness.published?.error, null);
    harness.deliver(mouseSample(generation, 3));
    harness.power.emit("resume");
    await new Promise<void>((resolve) => setImmediate(resolve));
    assert.equal(
      harness.generation,
      generation,
      "waits for the accepted write",
    );
  } finally {
    release.resolve();
    commit.mock.restore();
  }
  const resumed = await settledSnapshot(harness);
  assert.equal(resumed.observing, true);
  assert.equal(resumed.resumingAfterSleep, false);
  assert.equal(resumed.error, null);
  assert.equal(
    resumed.settings.recordingEnabled,
    before.settings.recordingEnabled,
  );
  assert.equal(resumed.notificationsPaused, false);
  assert.equal(harness.generation, generation + 1);
  harness.deliver(mouseSample(generation, 4));
  assert.equal(
    (await harness.api.getSnapshot()).counts[localDate()]?.W03?.mouse,
    2,
  );
  assert.equal(
    harness.notices,
    notices,
    "no delayed notification for the accepted write",
  );
  harness.deliver(mouseSample(harness.generation));
  assert.equal(
    (await harness.api.getSnapshot()).counts[localDate()]?.W03?.mouse,
    3,
  );
  assert.equal(harness.notices, notices + 1);
}

async function checkSleepWithNotificationsPaused(harness: Harness) {
  await harness.api.command("pause-notifications");
  const generation = harness.generation;
  const notices = harness.notices;
  let shutdowns = 0;
  harness.shutdown = async () => {
    if (++shutdowns === 1) throw new Error("helper-exit-unconfirmed");
  };
  try {
    harness.power.emit("suspend");
    harness.power.emit("resume");
    harness.power.emit("suspend");
    harness.power.emit("resume");
    harness.power.emit("resume");
    const resumed = await settledSnapshot(harness);
    assert.equal(resumed.error, null);
    assert.equal(resumed.observing, true);
    assert.equal(resumed.notificationsPaused, true);
    assert.equal(
      shutdowns,
      2,
      "an unconfirmed exit is retried before starting",
    );
    assert.equal(harness.generation, generation + 1);
    harness.deliver(mouseSample(harness.generation));
    assert.equal(
      (await harness.api.getSnapshot()).counts[localDate()]?.W03?.mouse,
      4,
    );
    assert.equal(harness.notices, notices);
  } finally {
    harness.shutdown = async () => {};
    await harness.api.command("resume-notifications");
  }
}

async function checkSleepDuringStartup(harness: Harness) {
  await harness.api.command("stop");
  const generation = harness.generation;
  const entered = deferred<void>();
  const release = deferred<void>();
  harness.start = () => {
    entered.resolve();
    return release.promise;
  };
  const start = harness.api.command("start");
  await entered.promise;
  try {
    harness.power.emit("suspend");
    harness.power.emit("resume");
    harness.start = async () => {};
    release.reject(new Error("helper-request-timeout"));
    const interrupted = await start;
    assert.equal(interrupted.observing, false);
    assert.equal(interrupted.error, null);
    assert.equal((await settledSnapshot(harness)).observing, true);
    assert.equal(harness.generation, generation + 1);
  } finally {
    harness.start = async () => {};
  }
}

async function checkStopWhileWaitingForResume(
  harness: Harness,
  confirmsExit: boolean,
) {
  const generation = harness.generation;
  const retrying = deferred<void>();
  const release = deferred<void>();
  harness.shutdown = async () => {
    harness.shutdown = () => {
      retrying.resolve();
      return release.promise;
    };
    throw new Error("helper-exit-unconfirmed");
  };
  try {
    harness.power.emit("suspend");
    harness.power.emit("resume");
    await retrying.promise;
    const stop = harness.api.command("stop");
    if (confirmsExit) release.resolve();
    else release.reject(new Error("helper-exit-unconfirmed"));
    const stopped = await stop;
    assert.equal(stopped.observing, false);
    assert.equal(stopped.errorKind, confirmsExit ? null : "observer");
    assert.equal(
      harness.generation,
      generation,
      "manual stop cancels waiting restart",
    );
  } finally {
    release.resolve();
    harness.shutdown = async () => {};
  }
  await harness.api.command("start");
}

async function checkStopDuringSleep(harness: Harness) {
  const generation = harness.generation;
  harness.power.emit("suspend");
  const stop = harness.api.command("stop");
  harness.power.emit("resume");
  await stop;
  harness.power.emit("suspend");
  harness.power.emit("resume");
  const stopped = await settledSnapshot(harness);
  assert.equal(stopped.observing, false);
  assert.equal(stopped.error, null);
  assert.equal(stopped.settings.recordingEnabled, false);
  assert.equal(harness.generation, generation);
  await harness.api.command("start");
}

async function checkSleepWithObserverFailure(harness: Harness) {
  const generation = harness.generation;
  harness.fault();
  harness.power.emit("suspend");
  harness.power.emit("resume");
  assert.equal((await settledSnapshot(harness)).errorKind, "observer");
  assert.equal(harness.generation, generation);
  await harness.api.command("start");
  harness.power.emit("suspend");
  harness.start = async () => {
    throw new Error("fixture start failure");
  };
  try {
    harness.power.emit("resume");
    const failed = await settledSnapshot(harness);
    assert.equal(failed.observing, false);
    assert.equal(failed.errorKind, "observer");
  } finally {
    harness.start = async () => {};
  }
  assert.equal((await harness.api.command("start")).observing, true);
}

async function checkSleepWithSaveFailure(harness: Harness) {
  const generation = harness.generation;
  const entered = deferred<void>();
  const release = deferred<void>();
  const exitRetried = deferred<void>();
  let exitAttempts = 0;
  harness.shutdown = async () => {
    if (++exitAttempts === 2) exitRetried.resolve();
    throw new Error("helper-exit-unconfirmed");
  };
  const commit = mock.method(SqliteRepository.prototype, "commit", async () => {
    entered.resolve();
    await release.promise;
    throw new Error("fixture commit failure");
  });
  try {
    harness.deliver(mouseSample(generation));
    await entered.promise;
    harness.power.emit("suspend");
    harness.power.emit("resume");
    await exitRetried.promise;
    await new Promise<void>((resolve) => setImmediate(resolve));
    release.resolve();
    const failed = await settledSnapshot(harness);
    assert.equal(failed.observing, false);
    assert.equal(failed.errorKind, "record-save");
    assert.equal(failed.pendingSave, true);
    assert.equal(harness.generation, generation);
  } finally {
    release.resolve();
    commit.mock.restore();
    harness.shutdown = async () => {};
  }
  const recovered = await harness.api.command("retry-save");
  assert.equal(recovered.error, null);
  assert.equal(recovered.observing, false);
  assert.equal(recovered.counts[localDate()]?.W03?.mouse, 5);
  assert.equal((await harness.api.command("start")).observing, true);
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
      5,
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
