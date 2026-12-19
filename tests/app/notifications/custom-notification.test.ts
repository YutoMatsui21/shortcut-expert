import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { mock, test, type TestContext } from "node:test";
import type { NotificationResult } from "../../../src/main/standard-notification.ts";
import type { ShortcutNotice } from "../../../src/shared/coach.ts";
import { noticeActionChannel } from "../../../src/shared/notification-ipc.ts";
import { deferred } from "../../support/fixtures.ts";

class FakeWindow extends EventEmitter {
  readonly webContents = Object.assign(new EventEmitter(), {
    ipc: new EventEmitter(),
    mainFrame: {},
    openHandler: undefined as (() => { action: string }) | undefined,
    setWindowOpenHandler(handler: () => { action: string }) {
      this.openHandler = handler;
    },
  });
  readonly loaded = deferred<void>();
  query: Record<string, string> | undefined;
  url: string | undefined;
  visible = false;
  destroyed = false;
  readonly options: Electron.BrowserWindowConstructorOptions;
  static windows: FakeWindow[] = [];

  constructor(options: Electron.BrowserWindowConstructorOptions) {
    super();
    this.options = options;
    FakeWindow.windows.push(this);
  }
  loadFile(_path: string, options: { query: Record<string, string> }) {
    this.query = options.query;
    return this.loaded.promise;
  }
  loadURL(url: string) {
    this.url = url;
    return this.loaded.promise;
  }
  showInactive() {
    assert.equal(this.destroyed, false);
    this.visible = true;
    this.emit("show");
  }
  isDestroyed() {
    return this.destroyed;
  }
  destroy() {
    assert.equal(this.destroyed, false);
    this.destroyed = true;
    this.visible = false;
    this.emit("closed");
  }
  action(action: unknown, senderFrame = this.webContents.mainFrame) {
    this.webContents.ipc.emit(noticeActionChannel, { senderFrame }, action);
  }
}

const area = { x: -1000, y: 42, width: 1000, height: 740 };
const app = { isPackaged: true };
const screen = { getPrimaryDisplay: () => ({ workArea: area }) };
mock.module("electron", {
  namedExports: {
    app,
    BrowserWindow: FakeWindow,
    screen,
  },
});
Object.assign(globalThis, { __dirname: "out/main" });
const { CustomNotifications } =
  await import("../../../src/main/custom-notification.ts");

const notice = {
  operation: "W03" as const,
  shortcut: "Win + ↑",
  label: "ウィンドウを最大化する",
};

function createAdapter(t: TestContext) {
  let activations = 0;
  const results: NotificationResult[] = [];
  const adapter = new CustomNotifications(
    () => activations++,
    (result) => results.push(result),
  );
  t.after(() => adapter.dispose());
  return {
    results,
    show(value: ShortcutNotice = notice) {
      const shown = adapter.show(value);
      return { shown, window: FakeWindow.windows.at(-1)! };
    },
    activations: () => activations,
    updateObservationState: (
      observing: boolean,
      notificationsPaused: boolean,
    ) => adapter.updateObservationState({ observing, notificationsPaused }),
    dispose: () => adapter.dispose(),
  };
}

void test("positions a nonactivating window and expires it four seconds after show", async (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const adapter = createAdapter(t);
  const { shown, window } = adapter.show();
  const { x, y, width, height, show, focusable, skipTaskbar, alwaysOnTop } =
    window.options;
  assert.equal(x! + width!, area.x + area.width - 16);
  assert.equal(y! + height!, area.y + area.height - 16);
  assert.deepEqual(
    [show, focusable, skipTaskbar, alwaysOnTop],
    [false, false, true, true],
  );
  assert.equal(window.query?.title, notice.shortcut);
  assert.equal(window.query?.body, notice.label);
  t.mock.timers.tick(4000);
  assert.equal(window.destroyed, false);
  window.loaded.resolve();
  assert.equal(await shown, true);
  t.mock.timers.tick(3999);
  assert.equal(window.visible, true);
  t.mock.timers.tick(1);
  assert.equal(window.destroyed, true);
});

void test("replaces older loads and only handles actions from the current window's main frame", async (t) => {
  const adapter = createAdapter(t);
  const older = adapter.show();
  const latest = adapter.show();
  older.window.loaded.resolve();
  assert.equal(await older.shown, false);
  latest.window.loaded.resolve();
  assert.equal(await latest.shown, true);
  older.window.action("open");
  latest.window.action("open", {});
  latest.window.action("unexpected");
  assert.equal(adapter.activations(), 0);
  assert.equal(latest.window.visible, true);
  latest.window.action("dismiss");
  assert.equal(latest.window.destroyed, true);
  assert.equal(adapter.activations(), 0);

  const next = adapter.show();
  next.window.loaded.resolve();
  assert.equal(await next.shown, true);
  next.window.action("open");
  next.window.action("open");
  assert.equal(adapter.activations(), 1);
  assert.equal(next.window.destroyed, true);
});

void test("keeps compound text and recovers from load failure and renderer exit", async (t) => {
  const adapter = createAdapter(t);
  const items = [notice, { ...notice, label: "別の操作" }, notice];
  const failed = adapter.show({ ...notice, items });
  assert.equal(
    failed.window.query?.body,
    `${notice.label}: Win + ↑\n別の操作: Win + ↑\nほか1件のショートカット`,
  );
  failed.window.loaded.reject(new Error("load failed"));
  assert.equal(await failed.shown, false);
  assert.equal(failed.window.destroyed, true);
  assert.equal(adapter.results.at(-1)?.status, "failed");

  const crashed = adapter.show();
  crashed.window.loaded.resolve();
  assert.equal(await crashed.shown, true);
  crashed.window.webContents.emit("render-process-gone");
  assert.equal(crashed.window.destroyed, true);
  assert.equal(adapter.results.at(-1)?.status, "failed");

  const pending = adapter.show();
  adapter.dispose();
  pending.window.loaded.resolve();
  assert.equal(await pending.shown, false);
  assert.equal(pending.window.destroyed, true);
});

void test("loads from the development renderer and blocks navigation and popups", async (t) => {
  const key = "ELECTRON_RENDERER_URL";
  const previous = process.env[key];
  process.env[key] = "http://localhost:5173/";
  app.isPackaged = false;
  t.after(() => {
    app.isPackaged = true;
    if (previous === undefined) delete process.env[key];
    else process.env[key] = previous;
  });
  const adapter = createAdapter(t);
  const { shown, window } = adapter.show();
  const url = new URL(window.url!);
  assert.equal(
    url.origin + url.pathname,
    "http://localhost:5173/notification.html",
  );
  assert.equal(url.searchParams.get("title"), notice.shortcut);
  assert.equal(url.searchParams.get("body"), notice.label);
  assert.deepEqual(window.webContents.openHandler?.(), { action: "deny" });
  const preventDefault = t.mock.fn();
  window.webContents.emit("will-navigate", { preventDefault });
  assert.equal(preventDefault.mock.callCount(), 1);
  window.loaded.resolve();
  assert.equal(await shown, true);
});

void test("rejects an unavailable display and discards a replaced window's load failure", async (t) => {
  const adapter = createAdapter(t);
  const unavailable = t.mock.method(
    screen,
    "getPrimaryDisplay",
    () => {
      throw new Error("display unavailable");
    },
    { times: 1 },
  );
  assert.equal(await adapter.show().shown, false);
  assert.equal(unavailable.mock.callCount(), 1);
  assert.equal(adapter.results.at(-1)?.status, "failed");

  const older = adapter.show();
  const latest = adapter.show();
  older.window.loaded.reject(new Error("window was replaced"));
  older.window.webContents.emit("render-process-gone");
  assert.equal(await older.shown, false);
  latest.window.loaded.resolve();
  assert.equal(await latest.shown, true);
  assert.equal(
    adapter.results.filter((result) => result.status === "failed").length,
    1,
  );
});

void test("stopping or pausing cancels an unfinished display without replay on resume", async (t) => {
  const adapter = createAdapter(t);
  for (const [observing, paused] of [
    [false, false],
    [true, true],
  ]) {
    const pending = adapter.show();
    adapter.updateObservationState(observing, paused);
    adapter.updateObservationState(true, false);
    pending.window.loaded.resolve();
    assert.equal(await pending.shown, false);
    assert.equal(pending.window.destroyed, true);
  }
  const visible = adapter.show();
  visible.window.loaded.resolve();
  assert.equal(await visible.shown, true);
  adapter.updateObservationState(true, true);
  assert.equal(visible.window.visible, true);
});
