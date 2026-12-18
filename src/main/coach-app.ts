import { join } from "node:path";
import {
  app,
  type BrowserWindow,
  dialog,
  Menu,
  nativeImage,
  screen,
  Tray,
  powerMonitor,
} from "electron";
import { localDate } from "../core/dates.ts";
import { DurableCoach } from "../core/durable-coach.ts";
import { SerialQueue } from "../core/serial-queue.ts";
import type { Snapshot } from "../shared/coach.ts";
import { registerCoachIpc } from "./coach-ipc.ts";
import { coachTrayMenu } from "./coach-tray.ts";
import { CoachWindow } from "./coach-window.ts";
import { CustomNotifications } from "./custom-notification.ts";
import { LoginStartup } from "./login-startup.ts";
import { ObservationLifecycle } from "./observation-lifecycle.ts";
import { ObserverClient } from "./observer.ts";
import { selectRepositoryWithRetry } from "./sqlite-repository.ts";
import {
  StandardNotifications,
  type NotificationResult,
} from "./standard-notification.ts";
import type { StartupMode } from "./startup-mode.ts";

const coachWindow = new CoachWindow();
let quitting = false;
export function showCoach(): void {
  coachWindow.show();
}

export async function runCoach(
  load: (window: BrowserWindow, mode: string) => Promise<void>,
  mode: StartupMode,
): Promise<void> {
  const { fixture } = mode;
  const validation = mode.validation
    ? new (await import("./validation-runtime.ts")).ValidationRuntime(mode)
    : undefined;
  const loginStartup = new LoginStartup(
    validation?.loginApi ??
      (process.platform === "win32" && app.isPackaged && !mode.validation
        ? app
        : null),
    process.execPath,
  );
  const withControls = (snapshot: Snapshot): Snapshot => ({
    ...snapshot,
    loginStartup: loginStartup.read(),
    resumingAfterSleep: !snapshot.observing && observation.willResume,
  });
  const currentSnapshot = () =>
    coachWindow.withWindowState(withControls(coach.snapshot()));
  let tray: Tray | null = null;
  let ticker: NodeJS.Timeout | undefined;
  let errorStop = false;
  let exiting: Promise<void> | null = null;
  let exitRequested = false;
  let stopRequests = 0;
  let deleteResume: boolean | null = null;
  const control = new SerialQueue();
  const observer = new ObserverClient(
    (candidate) => {
      validation?.naturalControl?.candidate(candidate);
      void coach.accept(candidate);
    },
    () => {
      coach.fault("Windowsの観測が停止しました。再開してください。");
    },
    fixture,
    mode.windowDiagnostics
      ? (counts) => validation?.naturalControl?.nativeDiagnostics(counts)
      : undefined,
  );
  const activateNotice = () => {
    validation?.activated();
    showCoach();
  };
  const reportNotice = (result: NotificationResult) => {
    validation?.notificationResult(result);
    if (result.status === "failed" || result.status === "unknown")
      console.error("COACH_NOTIFICATION_" + result.status.toUpperCase());
  };
  const fixtureNotification = validation?.createNotification;
  const customNotices =
    mode.osAcceptance || fixtureNotification
      ? undefined
      : new CustomNotifications(activateNotice, reportNotice);
  const notices =
    customNotices ??
    new StandardNotifications(
      activateNotice,
      reportNotice,
      fixtureNotification,
    );
  app.once("will-quit", () => notices.dispose());
  const publish = (snapshot: Snapshot) => {
    if (snapshot.error) observation.cancelRestart();
    const view = withControls(snapshot);
    validation?.naturalControl?.observe(snapshot);
    coachWindow.publish(view);
    if (tray) {
      tray.setToolTip(observationTooltip(view));
      tray.setContextMenu(
        Menu.buildFromTemplate(coachTrayMenu(view, command, showCoach, quit)),
      );
    }
    if (snapshot.error && !errorStop) {
      errorStop = true;
      void observer.stop().catch(() => {});
    }
  };
  const workerPath = join(__dirname, "storage-worker.cjs").replace(
    "app.asar",
    "app.asar.unpacked",
  );
  const common = {
    date: localDate,
    now: () => performance.now(),
    changed: (snapshot: Snapshot) => {
      customNotices?.updateObservationState(snapshot);
      publish(snapshot);
    },
  };
  const createDurableRuntime = async () => {
    const repository = await selectRepositoryWithRetry(
      app.getPath("userData"),
      workerPath,
      async () => {
        const answer = await dialog.showMessageBox({
          type: "error",
          message: "保存先を確認できません。",
          detail:
            "元のデータは変更していません。保存先へのアクセスを確認して再試行してください。",
          buttons: ["再試行", "終了"],
          defaultId: 0,
          cancelId: 1,
        });
        return answer.response === 0;
      },
    );
    const coach = new DurableCoach({
      ...common,
      repository,
      session: repository.session,
      notify: (value) => {
        validation?.naturalControl?.noticeRequested(
          value.operation,
          value.shortcut,
          value.items,
        );
        return notices.show(value);
      },
      capabilities: () => validation?.capabilities() ?? [],
    });
    return {
      repository,
      coach,
      tick: () => {
        void coach.tick();
      },
    };
  };
  const { repository, coach, tick } = await createDurableRuntime();
  const observation = new ObservationLifecycle({
    coach,
    observer,
    control,
    canStart: () =>
      !exitRequested &&
      stopRequests === 0 &&
      (!validation || validation.canStartObservation),
    started: () => {
      errorStop = false;
      publish(coach.snapshot());
    },
    startFailed: (error) => validation?.startFailed(error),
  });
  const suspend = () =>
    observation.suspend(deleteResume === true && stopRequests === 0);
  const resume = () => observation.resume();
  powerMonitor.on("suspend", suspend);
  powerMonitor.on("resume", resume);
  app.once("will-quit", () => {
    powerMonitor.off("suspend", suspend);
    powerMonitor.off("resume", resume);
  });
  await validation?.prepareRepository(repository);
  const startObservation = () => observation.start();
  const stopObservation = () => {
    observation.cancelRestart();
    return observation.stop();
  };
  const startRecording = async () => {
    if (coach.snapshot().pendingSave) return;
    if (coach.snapshot().error) await coach.initialize();
    if (coach.snapshot().error) return;
    await coach.setRecordingEnabled(true);
    await startObservation();
  };
  const stopRecording = async () => {
    await stopObservation();
    await coach.setRecordingEnabled(false);
  };
  const setStartup = (enabled: boolean) => {
    loginStartup.set(enabled);
    publish(coach.snapshot());
  };
  const retryRecordingSave = async () => {
    await coach.retrySave();
    if (deleteResume === null) return;
    if (coach.snapshot().error || coach.snapshot().pendingSave) return;
    const resume = deleteResume;
    deleteResume = null;
    if (resume) await startObservation();
  };
  const commands = new Map<string, () => void | Promise<void>>([
    ["pause-notifications", () => coach.pauseNotifications(true)],
    ["resume-notifications", () => coach.pauseNotifications(false)],
    ["stop", stopRecording],
    ["start", startRecording],
    ["enable-startup", () => setStartup(true)],
    ["disable-startup", () => setStartup(false)],
    ["retry-save", retryRecordingSave],
    ["quit", () => {}],
  ]);
  const command = (value: string) => {
    const stopping = value === "stop";
    if (stopping) {
      stopRequests++;
      observation.cancelRestart();
    }
    return control.run(async () => {
      try {
        if (exitRequested) return currentSnapshot();
        const execute = commands.get(value);
        if (!execute) throw new Error("Unknown command.");
        await execute();
        return currentSnapshot();
      } finally {
        if (stopping) stopRequests--;
      }
    });
  };
  const performQuit = async () => {
    exitRequested = true;
    // Drain earlier UI commands before stopping; prevent a queued start from reattaching hooks.
    await control.run(stopObservation);
    await coachWindow.flush(true);
    await coach.idle();
    const window = coachWindow.current;
    if (coach.snapshot().pendingSave && window) {
      const answer =
        validation?.quitResponse != null
          ? { response: validation.quitResponse }
          : await dialog.showMessageBox(window, {
              type: "warning",
              message: "未保存の記録または設定があります。",
              detail: "終了すると未保存分は失われます。",
              buttons: ["戻る", "未保存のまま終了"],
              defaultId: 0,
              cancelId: 0,
            });
      if (answer.response !== 1) {
        exitRequested = false;
        coachWindow.resumeBounds();
        showCoach();
        return;
      }
    }
    await coach.idle();
    await control.run(() => observer.shutdown());
    await repository.close();
    clearInterval(ticker);
    quitting = true;
    tray?.destroy();
    app.quit();
  };
  const quit = (): Promise<void> => {
    if (quitting) return Promise.resolve();
    if (!exiting)
      exiting = performQuit()
        .catch(() => {
          exitRequested = false;
          coachWindow.resumeBounds();
          coach.fault(
            "終了処理を確認できませんでした。保存状態を確認して終了を再試行してください。",
          );
          showCoach();
        })
        .finally(() => {
          exiting = null;
        });
    return exiting;
  };
  const deleteCounts = () =>
    control.run(async () => {
      if (exitRequested) return currentSnapshot();
      deleteResume ??= coach.snapshot().observing || observation.willResume;
      await observation.stop();
      await coach.deleteCounts();
      if (!coach.snapshot().error && !coach.snapshot().pendingSave) {
        const resume = deleteResume;
        deleteResume = null;
        if (resume) await startObservation();
      }
      return currentSnapshot();
    });
  registerCoachIpc(() => coachWindow.current, {
    getRecordSummary: (query) =>
      control.run(async () => {
        if (exitRequested) throw new Error("終了処理中です。");
        try {
          const today = localDate();
          return await coach.getRecordSummary(today, query);
        } catch {
          coach.storageFault(
            "記録を読み込めません。元のデータは保持しています。",
          );
          throw new Error("記録を読み込めません。");
        }
      }),
    getLearning: () =>
      control.run(async () => {
        if (exitRequested) throw new Error("終了処理中です。");
        const today = localDate();
        try {
          return await coach.getLearning(today);
        } catch {
          coach.storageFault(
            "一覧の記録を読み込めません。元のデータは保持しています。",
          );
          throw new Error("一覧を読み込めません。");
        }
      }),
    windowCommand: async (value) => {
      if (!exitRequested) coachWindow.command(value);
    },
    getRecords: async (from, to) => {
      if (exitRequested) throw new Error("終了処理中です。");
      try {
        return await repository.query(from, to);
      } catch {
        coach.storageFault(
          "保存データを読み込めません。元のデータは保持しています。",
        );
        throw new Error("記録を読み込めません。");
      }
    },
    getSnapshot: async () => {
      if (!exitRequested) await coach.tick();
      return currentSnapshot();
    },
    command: (value) =>
      value === "quit" ? quit().then(() => currentSnapshot()) : command(value),
    setLearningState: (operation, state) =>
      control.run(async () => {
        if (exitRequested) return currentSnapshot();
        await coach.setLearningState(operation, state);
        return currentSnapshot();
      }),
    deleteCounts,
  });
  await coach.initialize();
  app.on("before-quit", (event) => {
    if (!quitting) {
      event.preventDefault();
      void quit();
    }
  });
  const window = await coachWindow.create(load, () => quitting, {
    saved: coach.snapshot().settings.normalBounds,
    workAreas: () =>
      [
        screen.getPrimaryDisplay(),
        ...screen
          .getAllDisplays()
          .filter((display) => display.id !== screen.getPrimaryDisplay().id),
      ].map((display) => display.workArea),
    save: (bounds) => coach.setNormalBounds(bounds),
  });
  if (mode.showTray) {
    const iconPath = app.isPackaged
      ? join(process.resourcesPath, "icons", "icon.png")
      : join(app.getAppPath(), "build", "icon.png");

    const icon = nativeImage.createFromPath(iconPath);

    if (icon.isEmpty()) {
      throw new Error(`トレイアイコンを読み込めません: ${iconPath}`);
    }

    tray = new Tray(icon);
    tray.on("double-click", showCoach);
    const snapshot = coach.snapshot();
    if (!mode.background && (!snapshot.settings.opened || snapshot.error)) {
      showCoach();
      if (!snapshot.error) await coach.opened();
    }
  }
  window.on("focus", () => publish(coach.snapshot()));
  if (mode.naturalOperation === null) await control.run(startObservation);
  publish(coach.snapshot());
  ticker = setInterval(() => {
    if (exitRequested) return;
    tick();
  }, 1000);
  app.once("will-quit", () => clearInterval(ticker));
  const displaysChanged = () => {
    coachWindow.correctBounds();
  };
  screen.on("display-added", displaysChanged);
  screen.on("display-removed", displaysChanged);
  screen.on("display-metrics-changed", displaysChanged);
  await validation?.run({
    coach,
    observer,
    window,
    repository,
    workerPath,
    notices,
    command,
    startObservation,
    stopObservation,
    quit,
    showCoach,
    control,
    get ticker() {
      return ticker;
    },
    get quitting() {
      return quitting;
    },
    set quitting(value) {
      quitting = value;
    },
    get exitRequested() {
      return exitRequested;
    },
  });
}

function observationTooltip(snapshot: Snapshot): string {
  if (snapshot.error) return "確認が必要です";
  if (snapshot.resumingAfterSleep) return "計測の再開待ち";
  if (!snapshot.observing) return "全停止";
  return snapshot.notificationsPaused ? "記録中・通知停止" : "記録中";
}
