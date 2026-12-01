import type { DurableCoach } from "../core/durable-coach.ts";
import type { SerialQueue } from "../core/serial-queue.ts";
import type { Snapshot } from "../shared/coach.ts";
import { isHelperRequestTimeout } from "./observer-requests.ts";
import type { ObserverClient } from "./observer.ts";

type SleepCycle = { resumed: boolean; restart: boolean };

type Dependencies = {
  coach: DurableCoach;
  observer: Pick<ObserverClient, "start" | "stop" | "shutdown">;
  control: SerialQueue;
  canStart(): boolean;
  started(): void;
  startFailed(error: unknown): void;
};

const stopError = "観測の解除を確認できませんでした。再開時に初期化します。";

export class ObservationLifecycle {
  private sleep: SleepCycle | null = null;
  private starting = false;
  private needsHelperExit = false;
  private readonly deps: Dependencies;

  constructor(deps: Dependencies) {
    this.deps = deps;
  }

  get willResume(): boolean {
    return this.sleep?.restart === true;
  }

  cancelRestart(): void {
    if (this.sleep) this.sleep.restart = false;
  }

  async start(): Promise<void> {
    if (!this.canStart()) return;
    if (this.sleep) {
      this.sleep.restart = true;
      return;
    }
    await this.startAttempt(null);
  }

  private async startAttempt(cycle: SleepCycle | null): Promise<void> {
    this.starting = true;
    try {
      await this.startHelper(cycle);
    } catch (error) {
      this.handleStartFailure(cycle, error);
    } finally {
      this.starting = false;
    }
  }

  private canStart(): boolean {
    return this.deps.canStart() && !cannotStart(this.deps.coach.snapshot());
  }

  private canContinue(cycle: SleepCycle | null): boolean {
    return (
      this.sleep === cycle && (cycle?.restart ?? true) && this.deps.canStart()
    );
  }

  private async startHelper(cycle: SleepCycle | null): Promise<void> {
    const confirmed = await this.confirmHelperExit();
    if (!this.canContinue(cycle)) return;
    // Drain accepted writes and validate the current date before relaunch.
    await this.deps.coach.tick();
    if (!this.canContinue(cycle) || !this.canStart()) return;
    if (!confirmed) {
      this.deps.coach.fault(stopError);
      return;
    }
    const generation = await this.deps.observer.start();
    await this.beginObservation(cycle, generation);
  }

  private async beginObservation(
    cycle: SleepCycle | null,
    generation: number,
  ): Promise<void> {
    const { coach } = this.deps;
    if (!this.canContinue(cycle)) return;
    // The date or writer state can change again while the helper attaches.
    await coach.tick();
    if (!this.canContinue(cycle)) return;
    coach.begin(generation);
    if (coach.snapshot().observing) this.deps.started();
    else await this.stop();
  }

  private handleStartFailure(cycle: SleepCycle | null, error: unknown): void {
    const { coach, startFailed } = this.deps;
    if (this.sleep !== cycle && isStartTimeout(error)) return;
    startFailed(error);
    if (!coach.snapshot().error) coach.fault(startupError(error));
  }

  async stop(): Promise<void> {
    const cycle = this.sleep;
    this.deps.coach.stop();
    try {
      await this.deps.observer.stop(
        () => this.sleep !== cycle && this.needsHelperExit,
      );
    } catch {
      this.deps.coach.fault(stopError);
    }
  }

  suspend(restartAfterDeletion = false): void {
    if (this.sleep && !this.sleep.resumed) return;
    const snapshot = this.deps.coach.snapshot();
    const active = snapshot.observing || this.starting;
    this.sleep = this.newSleepCycle(snapshot, active || restartAfterDeletion);
    // Gate candidates, coverage and pending notifications before queued work can run.
    if (active || this.sleep.restart) {
      this.deps.coach.stop();
      this.needsHelperExit = true;
      void this.deps.control.run(() => this.confirmHelperExit());
    }
  }

  private newSleepCycle(snapshot: Snapshot, wasActive: boolean): SleepCycle {
    return {
      resumed: false,
      restart: !snapshot.error && (this.sleep?.restart ?? wasActive),
    };
  }

  resume(): void {
    const cycle = this.sleep;
    if (!cycle || cycle.resumed) return;
    cycle.resumed = true;
    void this.deps.control.run(() => this.resumeCycle(cycle));
  }

  private async resumeCycle(cycle: SleepCycle): Promise<void> {
    if (this.sleep !== cycle) return;
    try {
      if (await this.confirmHelperExit()) {
        if (this.canContinue(cycle)) await this.startAttempt(cycle);
      } else {
        await this.reportUnconfirmedExit(cycle);
      }
    } finally {
      if (this.sleep === cycle) this.sleep = null;
    }
  }

  private async reportUnconfirmedExit(cycle: SleepCycle): Promise<void> {
    const { coach } = this.deps;
    await coach.idle();
    if (this.sleep === cycle && !coach.snapshot().error) coach.fault(stopError);
  }

  private async confirmHelperExit(): Promise<boolean> {
    if (!this.needsHelperExit) return true;
    try {
      // A fresh helper cannot retain detection state from before suspend. If this
      // attempt spans sleep and times out, start() checks again before relaunch.
      await this.deps.observer.shutdown();
      this.needsHelperExit = false;
      return true;
    } catch {
      return false;
    }
  }
}

function isStartTimeout(error: unknown): boolean {
  if (isHelperRequestTimeout(error)) return true;
  return error instanceof Error && error.message === "helper-ready-timeout";
}

function cannotStart(snapshot: Snapshot): boolean {
  if (snapshot.observing) return true;
  if (snapshot.pendingSave) return true;
  if (snapshot.error) return true;
  return snapshot.settings.recordingEnabled === false;
}

function startupError(error: unknown): string {
  return error instanceof Error && error.message === "arranged-api-unavailable"
    ? "最大化判定に必要なWindows機能を取得できません。"
    : "Windowsの観測を開始できません。再開してください。";
}
