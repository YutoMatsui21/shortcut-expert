import { EventEmitter } from "node:events";
import { app, type BrowserWindow } from "electron";
import { localDate } from "../core/dates";
import { DurableCoach, type Capability } from "../core/durable-coach";
import type { SerialQueue } from "../core/serial-queue";
import { loginItemName } from "../main/login-startup";
import type { ObserverClient } from "../main/observer";
import { SqliteRepository } from "../main/sqlite-repository";
import type {
  StandardNotifications,
  NotificationResult,
} from "../main/standard-notification";
import type { StartupMode } from "../main/startup-mode.ts";
import { FinalInputTrials } from "./acceptance/final-input-trials";
import {
  runNaturalInputAcceptance,
  runTrialControl,
} from "./acceptance/natural-input-acceptance";
import { runNotificationAcceptance } from "./acceptance/notification-acceptance";
import { runUiAcceptance } from "./acceptance/ui-acceptance";
import { runActivationE2E } from "./e2e/activation";
import { runMigrationE2E } from "./e2e/migration";
import {
  seedComparisonCoverage,
  runRecordsComparisonE2E,
} from "./e2e/records-comparison";
import { runSettingsE2E } from "./e2e/settings";
import { StorageChecks } from "./e2e/shutdown-and-notifications";
import { runStorageE2E } from "./e2e/storage";
import { runSmoke } from "./smoke/application";

export type ValidationContext = {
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
  | Awaited<ReturnType<typeof runSmoke>>
  | Awaited<ReturnType<typeof runStorageE2E>>
  | Awaited<ReturnType<typeof runMigrationE2E>>
  | Awaited<ReturnType<typeof runRecordsComparisonE2E>>
  | Awaited<ReturnType<typeof runSettingsE2E>>
  | Awaited<ReturnType<typeof runActivationE2E>>
  | undefined;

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
    // Both OS acceptance modes exercise the real notification constructor.
    // The probe's unique sender identity is configured at startup.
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

  private async runOsAcceptance(context: ValidationContext) {
    const { coach, observer, ticker } = context;
    clearInterval(ticker);
    if (!this.mode.isolatedNotificationProbe) context.showCoach();
    if (!(coach instanceof DurableCoach))
      throw new Error("V01 requires isolated SQLite");
    if (this.mode.isolatedNotificationProbe) {
      const deadline = setTimeout(() => void context.quit(), 40_000);
      app.once("will-quit", () => clearTimeout(deadline));
    }
    await runNotificationAcceptance(coach, observer);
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
        this.runSelectedSuite(context),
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

  private runSelectedSuite(context: ValidationContext) {
    const { coach, window, repository, command } = context;
    const mode = this.mode;
    if (mode.activation) return this.runActivation(context);
    if (mode.settings)
      return runSettingsE2E(
        window,
        () => coach.snapshot(),
        command,
        repository,
        coach,
      );
    if (mode.comparison) return runRecordsComparisonE2E(window);
    if (mode.migration) return runMigrationE2E({ coach, window, repository });
    if (mode.storageE2E) return this.runStorage(context);
    return runSmoke(context, this.noticeResults);
  }

  private runActivation(context: ValidationContext) {
    const { coach, window, command, showCoach, standardNotices } = context;
    const mode = this.mode;
    return runActivationE2E({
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
    const checks = new StorageChecks(this, this.noticeResults);
    return runStorageE2E({
      coach,
      observer,
      window,
      repository,
      workerPath: context.workerPath,
      verifyNotifications: (sample) =>
        checks.verifyNotifications(context, sample),
      verifyPendingExit: () => checks.verifyPendingExit(context),
    });
  }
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
