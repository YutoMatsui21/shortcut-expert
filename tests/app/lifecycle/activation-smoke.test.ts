import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { registerHooks } from "node:module";
import { mock, test, type TestContext } from "node:test";
import type { BrowserWindow } from "electron";
import type { Snapshot } from "../../../src/shared/coach.ts";

const app = new EventEmitter();
const windows: BrowserWindow[] = [];

class FixtureNotification extends EventEmitter {
  show() {
    this.emit("show");
  }
}

async function loadActivationE2E() {
  const electron = mock.module("electron", {
    namedExports: {
      app,
      BrowserWindow: { getAllWindows: () => windows },
      Notification: FixtureNotification,
    },
  });
  const hooks = registerHooks({
    resolve(specifier, context, next) {
      return next(
        specifier === "../support/navigation"
          ? "../support/navigation.ts"
          : specifier,
        context,
      );
    },
  });
  try {
    const { runActivationE2E } =
      await import("../../../src/validation/e2e/activation.ts");
    const { StandardNotifications } =
      await import("../../../src/main/standard-notification.ts");
    return { runActivationE2E, StandardNotifications };
  } finally {
    hooks.deregister();
    electron.restore();
  }
}

const { runActivationE2E, StandardNotifications } = await loadActivationE2E();

type Scenario = { stopped: boolean; background: boolean; failed: boolean };

class ActivationWindow {
  private visible: boolean;
  private minimized = false;
  private page = "ショートカット一覧";
  private readonly state: Snapshot;

  constructor(background: boolean, state: Snapshot) {
    this.visible = !background;
    this.state = state;
  }

  readonly isVisible = () => this.visible;
  readonly isMinimized = () => this.minimized;
  readonly hide = () => {
    this.visible = false;
  };
  readonly minimize = () => {
    this.minimized = true;
  };
  readonly restore = () => {
    this.visible = true;
    this.minimized = false;
  };

  readonly webContents = {
    executeJavaScript: async (script: string) => {
      if (script.includes(".save-error-banner"))
        return this.state.error !== null;
      const page = script.match(/nav button\[aria-label="([^"]+)"\]/)?.[1];
      assert.ok(page);
      if (script.includes(".click()")) this.page = page;
      return page === this.page;
    },
  };
}

function activationState({ stopped, failed }: Scenario): Snapshot {
  return {
    counts: {},
    settings: { muted: [], opened: true, recordingEnabled: !stopped },
    observing: !stopped && !failed,
    notificationsPaused: false,
    error: failed ? "fixture initialization failure" : null,
    pendingSave: false,
  };
}

function fixtureCommand(state: Snapshot, commands: string[]) {
  return async (value: string): Promise<Snapshot> => {
    commands.push(value);
    if (value === "pause-notifications") state.notificationsPaused = true;
    if (value === "start" || value === "stop") {
      state.observing = value === "start";
      state.settings = { ...state.settings, recordingEnabled: state.observing };
    }
    return state;
  };
}

function traceActivation(window: ActivationWindow, state: Snapshot) {
  const direct: { minimized: boolean }[] = [];
  const fromNotification: Pick<
    Snapshot,
    "observing" | "notificationsPaused"
  >[] = [];
  return {
    direct,
    fromNotification,
    activate() {
      direct.push({ minimized: window.isMinimized() });
      window.restore();
    },
    activateFromNotification() {
      const { observing, notificationsPaused } = state;
      fromNotification.push({ observing, notificationsPaused });
      window.restore();
    },
  };
}

function fixtureActivation(t: TestContext, scenario: Scenario) {
  const state = activationState(scenario);
  const window = new ActivationWindow(scenario.background, state);
  const windowAdapter = window as unknown as BrowserWindow;
  windows.push(windowAdapter);
  const starts: string[][] = [];
  const secondInstance = (_event: unknown, args: string[]) => {
    starts.push(args);
    if (!args.includes("--login-startup")) window.restore();
  };
  app.on("second-instance", secondInstance);
  const commands: string[] = [];
  const notificationEvents: EventEmitter[] = [];
  const activation = traceActivation(window, state);
  const notifications = new StandardNotifications(
    activation.activateFromNotification,
    () => {},
    () => {
      const event = new FixtureNotification();
      notificationEvents.push(event);
      return event;
    },
  );
  t.after(() => {
    notifications.dispose();
    app.off("second-instance", secondInstance);
    windows.pop();
  });
  return {
    state,
    commands,
    starts,
    notificationEvents,
    activation,
    options: {
      ...scenario,
      window: windowAdapter,
      snapshot: () => structuredClone(state),
      command: fixtureCommand(state, commands),
      activate: activation.activate,
      notifications,
      notificationEvents,
    },
  };
}

test("stopped sign-in can open and restore the existing window before the next boot", async (t) => {
  const fixture = fixtureActivation(t, {
    stopped: true,
    background: true,
    failed: false,
  });
  const report = await runActivationE2E(fixture.options);
  assert.deepEqual(fixture.starts, [["--login-startup"], [], []]);
  assert.deepEqual(fixture.commands, [
    "start",
    "pause-notifications",
    "stop",
    "start",
  ]);
  assert.equal(fixture.notificationEvents.length, 1);
  assert.deepEqual(fixture.activation.fromNotification, [
    { observing: false, notificationsPaused: true },
  ]);
  assert.deepEqual(fixture.activation.direct, [
    { minimized: true },
    { minimized: false },
  ]);
  assert.equal(fixture.state.observing, true);
  assert.deepEqual(report, {
    activationColdOpened: true,
    activationExistingWindow: true,
    activationPreservesStopPause: true,
    savedMeasurementStop: true,
    backgroundStartup: true,
  });
});

test("initialization failure shows the existing window without issuing a measurement command", async (t) => {
  const fixture = fixtureActivation(t, {
    stopped: false,
    background: false,
    failed: true,
  });
  assert.deepEqual(await runActivationE2E(fixture.options), {
    activationInitializationFailure: true,
  });
  assert.deepEqual(fixture.starts, [[]]);
  assert.deepEqual(fixture.commands, []);
  assert.equal(fixture.notificationEvents.length, 0);
  assert.deepEqual(fixture.activation.direct, [{ minimized: false }]);
  assert.equal(fixture.state.observing, false);
  assert.equal(fixture.state.error, "fixture initialization failure");
});
