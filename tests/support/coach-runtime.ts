import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { mkdtemp, writeFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import * as path from "node:path";
import { mock, type TestContext } from "node:test";
import type { MenuItemConstructorOptions } from "electron";
import type { registerCoachIpc } from "../../src/main/coach-ipc.ts";
import { loginItemName, loginItemArgs } from "../../src/main/login-startup.ts";
import { startupMode } from "../../src/main/startup-mode.ts";
import type { ObserverCandidate, Snapshot } from "../../src/shared/coach.ts";

export async function startCoachRuntime(t: TestContext, source?: string) {
  const root = await mkdtemp(path.join(tmpdir(), "coach-composition-"));
  setFixtureResourcesPath(t, root);
  if (source !== undefined)
    await writeFile(path.join(root, "counts.json"), source);
  mockStorageWorkerPath();
  const harness = mockCoachRuntime(root);
  const { runCoach } = await import("../../src/main/coach-app.ts");
  t.after(async () => {
    if (harness.api && !harness.quits) await harness.api.command("quit");
    await rm(root, { recursive: true, force: true });
    Reflect.deleteProperty(globalThis, "__dirname");
  });
  await runCoach(async () => {}, startupMode([]));
  return { root, harness };
}

function setFixtureResourcesPath(t: TestContext, root: string) {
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

export type Requests = Required<Parameters<typeof registerCoachIpc>[1]>;

function mockCoachRuntime(root: string) {
  const harness = {
    api: undefined! as Requests,
    deliver: undefined! as (candidate: ObserverCandidate) => void,
    fault: undefined! as () => void,
    generation: 0,
    quits: 0,
    notices: 0,
    noticeStates: [] as Pick<Snapshot, "observing" | "notificationsPaused">[],
    start: async () => {},
    shutdown: async () => {},
    power: new EventEmitter(),
    startupEnabled: false,
    published: undefined as Snapshot | undefined,
    window: new EventEmitter(),
    trayMenu: [] as MenuItemConstructorOptions[],
  };
  mockElectron(root, harness);
  mockCoachModules(harness);
  mockExternalEffects(harness);
  return harness;
}

export type Harness = ReturnType<typeof mockCoachRuntime>;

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
      Notification: class {},
      nativeImage: { createFromPath: () => ({ isEmpty: () => false }) },
      screen: new EventEmitter(),
      powerMonitor: harness.power,
      Tray: class {
        on() {}
        setToolTip() {}
        setContextMenu(menu: MenuItemConstructorOptions[]) {
          harness.trayMenu = menu;
        }
        destroy() {}
      },
    },
  });
}

function mockCoachModules(harness: Harness) {
  mock.module("../../src/main/coach-window.ts", {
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
  mock.module("../../src/main/coach-ipc.ts", {
    namedExports: {
      registerCoachIpc: (_window: unknown, requests: Requests) => {
        harness.api = requests;
      },
    },
  });
  mock.module("../../src/main/observer.ts", {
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
  mock.module("../../src/main/custom-notification.ts", {
    namedExports: {
      CustomNotifications: class {
        async show() {
          harness.notices++;
          return true;
        }
        updateObservationState({ observing, notificationsPaused }: Snapshot) {
          harness.noticeStates.push({ observing, notificationsPaused });
        }
        dispose() {}
      },
    },
  });
  mock.module("../../src/main/validation-runtime.ts", {
    namedExports: {
      ValidationRuntime: class {
        constructor() {
          assert.fail("normal startup must not load fixtures");
        }
      },
    },
  });
}
