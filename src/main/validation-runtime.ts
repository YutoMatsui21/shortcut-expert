import { EventEmitter } from "node:events";
import { join } from "node:path";
import { app, type BrowserWindow } from "electron";
import * as electron from "electron";
import { localDate } from "../core/dates";
import { DurableCoach, type Capability } from "../core/durable-coach";
import type { SerialQueue } from "../core/serial-queue";
import { runActivationSmoke } from "./activation-smoke";
import { FinalInputTrials } from "./final-input-trials";
import { loginItemName } from "./login-startup";
import { runMigrationSmoke } from "./migration-smoke";
import {
  runNaturalInputAcceptance,
  runTrialControl,
} from "./natural-input-acceptance";
import { runNotificationAcceptance } from "./notification-acceptance";
import type { ObserverClient } from "./observer";
import {
  seedComparisonCoverage,
  runRecordsComparisonSmoke,
} from "./records-comparison-smoke";
import { runSettingsSmoke } from "./settings-smoke";
import { SqliteRepository } from "./sqlite-repository";
import type {
  StandardNotifications,
  NotificationResult,
} from "./standard-notification";
import { notificationProbeId } from "./startup-data.ts";
import type { StartupMode } from "./startup-mode.ts";
import { runStorageSmoke } from "./storage-smoke";
import { runUiAcceptance } from "./ui-acceptance";

type ValidationContext = {
  coach: DurableCoach;
  observer: ObserverClient;
  window: BrowserWindow;
  repository: SqliteRepository;
  workerPath: string;
  standardNotices: StandardNotifications;
  command(value: string): Promise<import("../shared/coach").Snapshot>;
  startObservation(): Promise<void>;
  stopObservation(): Promise<void>;
  quit(): Promise<void>;
  showCoach(): void;
  control: SerialQueue;
  readonly ticker: NodeJS.Timeout | undefined;
  quitting: boolean;
  readonly exitRequested: boolean;
};

type FixtureReport =
  | Awaited<ReturnType<typeof runStorageSmoke>>
  | Awaited<ReturnType<typeof runMigrationSmoke>>
  | Awaited<ReturnType<typeof runRecordsComparisonSmoke>>
  | Awaited<ReturnType<typeof runSettingsSmoke>>
  | Awaited<ReturnType<typeof runActivationSmoke>>
  | undefined;

function waitForPacedNotification(sequence: number): Promise<void> {
  if (sequence === 1) console.log("V01_CADENCE paced");
  return new Promise((resolve) =>
    setTimeout(resolve, sequence === 1 ? 3000 : 9000),
  );
}

// Loaded only for an explicit validation entry. It uses production commands and shutdown.
export class ValidationRuntime {
  naturalControl: ReturnType<typeof runNaturalInputAcceptance> | undefined;
  private naturalArming = false;
  quitResponse: number | null = null;
  private noticeResults: NotificationResult[] = [];
  private noticeEvents: EventEmitter[] = [];
  private mode: StartupMode;
  constructor(mode: StartupMode) {
    this.mode = mode;
  }
  get loginApi() {
    if (!this.mode.fixture) return undefined;
    // Replace only the Windows registration boundary; never touch the real Run key.
    let enabled = false;
    return {
      getLoginItemSettings: (options: { path: string; args: string[] }) => ({
        openAtLogin: false,
        launchItems: enabled
          ? [
              {
                name: loginItemName,
                scope: "user",
                enabled,
                path: options.path.replace(/^"|"$/g, ""),
                args: options.args,
              },
            ]
          : [],
      }),
      setLoginItemSettings: (value: { openAtLogin: boolean }) => {
        enabled = value.openAtLogin;
      },
    };
  }
  // Migration verifies legacy data without adding fresh coverage through renderer snapshot reads.
  get canStartObservation() {
    return (
      !this.mode.migration &&
      (this.mode.naturalOperation === null || this.naturalArming)
    );
  }
  capabilities(): Capability[] {
    return this.mode.fixture
      ? [{ operation: "W03", revision: "fixture-v1" }]
      : [];
  }
  activated() {
    if (this.mode.osAcceptance) console.log("V01_ACTIVATION instance");
  }
  notificationResult(result: NotificationResult) {
    if (this.mode.osAcceptance)
      console.log("V01_DELIVERY " + JSON.stringify(result));
    if (this.mode.fixture && !this.mode.osAcceptance)
      this.noticeResults.push(result);
  }
  get createNotification() {
    if (this.mode.isolatedNotificationProbe) {
      const token = notificationProbeId()!.slice(-32);
      return (options: Electron.NotificationConstructorOptions) =>
        new electron.Notification({
          ...options,
          title: `${options.title} ${token}`,
        });
    }
    const capture = this.mode.fixture && !this.mode.osAcceptance;
    return capture || this.mode.isolatedAutomation
      ? () => {
          const events = new EventEmitter();
          if (capture) this.noticeEvents.push(events);
          return Object.assign(events, {
            show: () => {
              events.emit("show");
            },
          });
        }
      : undefined;
  }
  startFailed(error: unknown) {
    if (this.mode.fixture)
      console.error(
        "COACH_FIXTURE_START_FAILED " +
          (error instanceof Error ? error.message : "unknown"),
      );
  }
  async prepareRepository(repository: SqliteRepository) {
    if (this.mode.activationFailure)
      repository.load = async () => {
        throw new Error("fixture initialization failure");
      };
    if (this.mode.comparison) {
      if (!(repository instanceof SqliteRepository))
        throw new Error("Comparison fixture requires isolated SQLite");
      await seedComparisonCoverage(repository);
    }
  }
  async run(context: ValidationContext): Promise<void> {
    const mode = this.mode;
    if (!mode.fixture && mode.naturalOperation !== null) {
      this.runNatural(context, mode.naturalOperation);
      return;
    }
    if (mode.osAcceptance) return this.runOsAcceptance(context);
    if (mode.uiAcceptance) return this.runUi(context);
    if (mode.fixture) await this.runFixture(context);
  }

  private runNatural(
    context: ValidationContext,
    naturalOperation: NonNullable<StartupMode["naturalOperation"]>,
  ) {
    const { coach, startObservation, stopObservation, quit, control } = context;
    const deps = {
      snapshot: () => coach.snapshot(),
      start: (paused) =>
        control.run(async () => {
          this.naturalArming = true;
          try {
            await startObservation();
            coach.pauseNotifications(paused);
          } finally {
            this.naturalArming = false;
          }
        }),
      stop: () => control.run(stopObservation),
      idle: () => coach.idle(),
    } satisfies Pick<
      Parameters<typeof runNaturalInputAcceptance>[1],
      "snapshot" | "start" | "stop" | "idle"
    >;
    this.naturalControl =
      naturalOperation === "ALL"
        ? runTrialControl(
            app.getPath("userData"),
            deps,
            quit,
            "ALL",
            (start) =>
              new FinalInputTrials(
                {
                  ...deps,
                  start,
                  date: localDate,
                  configure: async (states) => {
                    for (const [op, state] of Object.entries(states))
                      await coach.setLearningState(
                        op as import("../shared/coach").OperationId,
                        state!,
                      );
                  },
                },
                this.mode.isolatedAutomation,
              ),
            {
              countdown: !this.mode.isolatedAutomation,
              numberedStatus: this.mode.isolatedAutomation,
            },
          )
        : runNaturalInputAcceptance(
            app.getPath("userData"),
            {
              ...deps,
              configure: (state) =>
                coach.setLearningState(naturalOperation, state),
            },
            quit,
            naturalOperation,
          );
    app.once("will-quit", () => this.naturalControl?.dispose());
  }

  private async runOsAcceptance({
    coach,
    observer,
    showCoach,
    ticker,
    quit,
  }: ValidationContext) {
    clearInterval(ticker);
    if (!this.mode.isolatedNotificationProbe) showCoach();
    if (!(coach instanceof DurableCoach))
      throw new Error("V01 requires isolated SQLite");
    if (this.mode.isolatedNotificationProbe) {
      const deadline = setTimeout(() => void quit(), 40_000);
      app.once("will-quit", () => clearTimeout(deadline));
    }
    const visualProbe =
      this.mode.isolatedNotificationProbe &&
      process.env.COACH_E2E_VISUAL_BANNERS === "1";
    await runNotificationAcceptance(
      coach,
      observer,
      visualProbe ? waitForPacedNotification : undefined,
    );
  }

  private async runUi({ window, showCoach, quit }: ValidationContext) {
    showCoach();
    try {
      await runUiAcceptance(window);
    } catch (error) {
      console.error("V03_MATRIX_FAILED", error);
      await quit();
      return;
    }
    console.log(
      "V03_READY fixture-only; real input observation disabled; exit via tray",
    );
    if (this.mode.uiExit) await quit();
  }

  private async runFixture(context: ValidationContext) {
    const { ticker, stopObservation, coach, observer, repository } = context;
    clearInterval(ticker);
    let deadline: NodeJS.Timeout | undefined;
    let report: FixtureReport;
    try {
      report = await Promise.race([
        this.runFixtureSmoke(context),
        new Promise<never>((_, reject) => {
          deadline = setTimeout(
            () => reject(new Error("smoke-timeout")),
            25_000,
          );
        }),
      ]);
      await stopObservation();
    } catch (error) {
      report = undefined;
      console.error("COACH_SMOKE_STAGE_FAILED " + validationError(error));
    } finally {
      clearTimeout(deadline);
      clearInterval(ticker);
      coach.stop();
      await observer.shutdown();
      await repository.close();
      context.quitting = true;
      finishFixture(report);
    }
  }

  private runFixtureSmoke(context: ValidationContext) {
    const { coach, window, repository, command } = context;
    const mode = this.mode;
    if (mode.activation) return this.runActivation(context);
    if (mode.settings)
      return runSettingsSmoke(
        window,
        () => coach.snapshot(),
        command,
        repository,
        coach,
      );
    if (mode.comparison) return runRecordsComparisonSmoke(window);
    if (mode.migration) return runMigrationSmoke({ coach, window, repository });
    return this.runStorage(context);
  }

  private runActivation(context: ValidationContext) {
    const { coach, window, command, showCoach, standardNotices } = context;
    const mode = this.mode;
    return runActivationSmoke({
      window,
      snapshot: () => coach.snapshot(),
      command,
      activate: showCoach,
      failed: mode.activationFailure,
      stopped: mode.activationStopped,
      background: mode.background,
      notifications: standardNotices,
      notificationEvents: this.noticeEvents,
    });
  }

  private runStorage(context: ValidationContext) {
    const { coach, observer, window, repository } = context;
    return runStorageSmoke({
      coach,
      observer,
      window,
      repository,
      workerPath: context.workerPath,
      verifyNotifications: (sample) =>
        this.verifyNotifications(context, sample),
      verifyPendingExit: () => this.verifyPendingExit(context),
    });
  }

  private async verifyNotifications(
    context: ValidationContext,
    sample: Parameters<
      NonNullable<Parameters<typeof runStorageSmoke>[0]["verifyNotifications"]>
    >[0],
  ) {
    const { coach, observer, stopObservation } = context;
    await stopObservation();
    const generation = await observer.start();
    coach.begin(generation);
    coach.pauseNotifications(false);
    const before = coach.snapshot().counts[localDate()]?.W03?.mouse ?? 0;
    const offset = this.noticeResults.length;
    for (let sequence = 1; sequence <= 3; sequence++) {
      await observer.inject({
        ...sample,
        generation,
        sequence,
        transaction: sequence,
        origin: "mouse",
        route: "max-button",
      });
    }
    await coach.idle();
    const results = this.noticeResults.slice(offset);
    if (coach.snapshot().counts[localDate()]?.W03?.mouse !== before + 3)
      throw new Error("standard-notification-fixture");
    if (!noticesDelivered(results))
      throw new Error("standard-notification-fixture");
  }

  private async verifyPendingExit(context: ValidationContext) {
    const { coach, repository, window, quit, command } = context;
    window.show();
    const save = repository.saveSettings.bind(repository);
    repository.saveSettings = async () => {
      throw new Error("fixture quit settings failure");
    };
    this.quitResponse = 0;
    try {
      await coach.setNormalBounds(window.getNormalBounds());
      await Promise.all([
        quit(),
        command("start"),
        quit(),
        command("retry-save"),
      ]);
      this.checkPendingExit(context);
    } finally {
      repository.saveSettings = save;
      this.quitResponse = null;
    }
    await command("retry-save");
    if (coach.snapshot().pendingSave || coach.snapshot().observing)
      throw new Error("durable-quit-retry-stopped");
  }

  private checkPendingExit(context: ValidationContext) {
    const { coach } = context;
    if (exitWasCancelled(context)) return;
    throw new Error(
      "durable-quit-cancel-pending " +
        JSON.stringify({
          quitting: context.quitting,
          pending: coach.snapshot().pendingSave,
          observing: coach.snapshot().observing,
          exitRequested: context.exitRequested,
        }),
    );
  }
}

function exitWasCancelled(context: ValidationContext) {
  if (context.quitting || !context.coach.snapshot().pendingSave) return false;
  return !context.coach.snapshot().observing && !context.exitRequested;
}

function noticesDelivered(results: NotificationResult[]) {
  const statuses = ["requested", "api-returned", "show-event"];
  if (
    statuses.some(
      (status) =>
        results.filter((value) => value.status === status).length !== 3,
    )
  )
    return false;
  return new Set(results.map((value) => value.id)).size === 3;
}

function validationError(error: unknown) {
  return error instanceof Error ? (error.stack ?? error.message) : "unknown";
}

function finishFixture(report: FixtureReport) {
  if (report)
    console.log(
      "COACH_SMOKE_OK " + JSON.stringify({ ...report, hooksStopped: true }),
    );
  else console.error("COACH_SMOKE_FAILED");
  app.exit(report ? 0 : 1);
}
