import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import { extname } from "node:path";
import { test, type TestContext } from "node:test";
import { localDate } from "../../../src/core/dates.ts";
import type { runActivationSmoke } from "../../../src/main/activation-smoke.ts";
import { startupMode } from "../../../src/main/startup-mode.ts";
import type { runStorageSmoke } from "../../../src/main/storage-smoke.ts";
import type { ValidationRuntime } from "../../../src/main/validation-runtime.ts";
import { deferred, v2Fixture } from "../../support/fixtures.ts";

type Context = Parameters<ValidationRuntime["run"]>[0];
type StorageSmoke = typeof runStorageSmoke;
type ShutdownSteps = Partial<
  Record<"observer" | "repository", () => Promise<void>>
>;

function storageContext(
  runtime: ValidationRuntime,
  deliver: boolean,
  shutdown: ShutdownSteps = {},
) {
  const done: string[] = [];
  const injected: number[] = [];
  const state = {
    counts: { [localDate()]: { W03: { mouse: 0 } } },
    observing: false,
    pendingSave: false,
  };
  const repository = {
    saveSettings: async () => {},
    close: async () => {
      await shutdown.repository?.();
      done.push("repository");
    },
  };
  const quit = async () => {
    assert.equal(runtime.quitResponse, 0);
    await assert.rejects(
      repository.saveSettings(),
      /fixture quit settings failure/,
    );
    state.pendingSave = true;
  };
  const command = async (value: string) => {
    if (value === "retry-save" && runtime.quitResponse === null)
      state.pendingSave = false;
    return state;
  };
  const context = {
    repository,
    window: { show() {}, getNormalBounds: () => ({ width: 800 }) },
    coach: {
      snapshot: () => state,
      begin() {},
      pauseNotifications() {},
      idle: async () => {},
      setNormalBounds: async () => {},
      stop: () => done.push("coach"),
    },
    observer: {
      start: async () => 2,
      inject: async (
        candidate: Parameters<Context["observer"]["inject"]>[0],
      ) => {
        assert.equal(candidate.generation, 2);
        injected.push(candidate.sequence);
        state.counts[localDate()]!.W03.mouse++;
        deliverNotice(
          runtime,
          String(candidate.transaction),
          deliver || candidate.sequence !== 3,
        );
      },
      shutdown: async () => {
        await shutdown.observer?.();
        done.push("observer");
      },
    },
    stopObservation: async () => {
      done.push("stop");
    },
    quit,
    command,
    quitting: false,
    exitRequested: false,
  } as unknown as Context;
  return { context, done, injected, repository, state };
}

function deliverNotice(runtime: ValidationRuntime, id: string, shown: boolean) {
  runtime.notificationResult({ id, status: "requested" });
  runtime.notificationResult({ id, status: "api-returned" });
  if (shown) runtime.notificationResult({ id, status: "show-event" });
}

function mockBundledImports(t: TestContext) {
  // The bundled smoke runners use extensionless TypeScript imports.
  const bundledImports = registerHooks({
    resolve(specifier, context, next) {
      const sourceImport =
        context.parentURL?.includes("/src/") &&
        specifier.startsWith(".") &&
        !extname(specifier);
      return next(sourceImport ? specifier + ".ts" : specifier, context);
    },
  });
  t.after(() => bundledImports.deregister());
}

function mockSmokeRunners(t: TestContext, exits: number[]) {
  mockBundledImports(t);
  const app = { exit: (code: number) => exits.push(code) };
  t.mock.module("electron", {
    namedExports: {
      app,
      BrowserWindow: class {},
      screen: {},
      powerMonitor: {},
      Notification: class {},
    },
  });
  t.mock.module("../../../src/main/storage-smoke.ts", {
    namedExports: {
      runStorageSmoke: async ({
        verifyPendingExit,
        verifyNotifications,
      }: Parameters<StorageSmoke>[0]) => {
        assert.ok(verifyPendingExit);
        await verifyPendingExit();
        assert.ok(verifyNotifications);
        await verifyNotifications(v2Fixture());
        return { fixtureOnly: true };
      },
      waitFor: async () => {},
    },
  });
  const activation = t.mock.fn(
    async (options: Parameters<typeof runActivationSmoke>[0]) => {
      assert.equal(options.stopped, true);
      assert.equal(options.background, true);
      return { activated: true };
    },
  );
  t.mock.module("../../../src/main/activation-smoke.ts", {
    namedExports: { runActivationSmoke: activation },
  });
  const customNotification = t.mock.fn(async () => ({
    customNotificationWindow: true,
  }));
  t.mock.module("../../../src/main/custom-notification-smoke.ts", {
    namedExports: { runCustomNotificationSmoke: customNotification },
  });
  return { activation, customNotification };
}

async function assertStorageValidation(
  runtime: ValidationRuntime,
  deliver: boolean,
  shutdown?: ShutdownSteps,
) {
  const fixture = storageContext(runtime, deliver, shutdown);
  await runtime.run(fixture.context);
  assert.deepEqual(fixture.injected, [1, 2, 3]);
  await fixture.repository.saveSettings();
  assert.equal(runtime.quitResponse, null);
  assert.equal(fixture.state.pendingSave, false);
  assert.equal(fixture.context.quitting, true);
  assert.deepEqual(
    fixture.done,
    deliver
      ? ["stop", "stop", "coach", "observer", "repository"]
      : ["stop", "coach", "observer", "repository"],
  );
}

function pauseShutdownStep() {
  const started = deferred<void>();
  const release = deferred<void>();
  return {
    started: started.promise,
    release: release.resolve,
    wait: () => {
      started.resolve();
      return release.promise;
    },
  };
}

async function assertShutdownBeforeReport(
  runtime: ValidationRuntime,
  assertNoReport: () => void,
) {
  const observer = pauseShutdownStep();
  const repository = pauseShutdownStep();
  let repositoryStarted = false;
  const run = assertStorageValidation(runtime, true, {
    observer: observer.wait,
    repository: () => {
      repositoryStarted = true;
      return repository.wait();
    },
  });
  try {
    await Promise.race([observer.started, run]);
    assert.equal(
      repositoryStarted,
      false,
      "repository closed while helper was still running",
    );
    assertNoReport();
    observer.release();
    await Promise.race([repository.started, run]);
    assertNoReport();
  } finally {
    observer.release();
    repository.release();
    await run;
  }
}

void test("fixture startup runs the selected validation and reports its result after shutdown", async (t) => {
  t.mock.timers.enable({ apis: ["Date"], now: new Date(2026, 10, 30, 12) });
  const exits: number[] = [];
  const { activation, customNotification } = mockSmokeRunners(t, exits);
  const { ValidationRuntime } =
    await import("../../../src/main/validation-runtime.ts");
  const successLog = t.mock.method(console, "log", () => {});
  const errorLog = t.mock.method(console, "error", () => {});

  const storage = startupMode(["--storage-smoke"]);
  await assertShutdownBeforeReport(new ValidationRuntime(storage), () => {
    assert.deepEqual(exits, []);
    assert.equal(successLog.mock.callCount(), 0);
  });
  await assertStorageValidation(new ValidationRuntime(storage), false);

  const activationMode = startupMode([
    "--coach-smoke",
    "--activation-smoke",
    "--activation-stopped-smoke",
    "--login-startup-smoke",
  ]);
  const runtime = new ValidationRuntime(activationMode);
  const fixture = storageContext(runtime, true);
  await runtime.run(fixture.context);
  assert.equal(activation.mock.callCount(), 1);
  assert.deepEqual(fixture.injected, []);
  assert.deepEqual(exits, [0, 1, 0]);
  assert.match(
    String(successLog.mock.calls[0]?.arguments[0]),
    /COACH_SMOKE_OK .*"hooksStopped":true/,
  );
  assert.match(
    String(errorLog.mock.calls[0]?.arguments[0]),
    /standard-notification-fixture/,
  );
  assert.equal(errorLog.mock.calls.at(-1)?.arguments[0], "COACH_SMOKE_FAILED");

  const custom = new ValidationRuntime(
    startupMode(["--coach-smoke", "--custom-notification-smoke"]),
  );
  assert.equal(custom.createNotification, undefined);
  const displayFixture = storageContext(custom, true);
  await custom.run(displayFixture.context);
  assert.equal(customNotification.mock.callCount(), 1);
  assert.deepEqual(displayFixture.injected, []);
  assert.deepEqual(exits, [0, 1, 0, 0]);
  assert.match(
    String(successLog.mock.calls.at(-1)?.arguments[0]),
    /COACH_SMOKE_OK .*"customNotificationWindow":true/,
  );

  const acceptance = "--os-notification-acceptance";
  assert.equal(
    new ValidationRuntime(startupMode([acceptance])).createNotification,
    undefined,
  );
  assert.equal(
    new ValidationRuntime(
      startupMode([acceptance, "--isolated-notification-probe"]),
    ).createNotification,
    undefined,
    "sender isolation must preserve the product's title and body",
  );
});
