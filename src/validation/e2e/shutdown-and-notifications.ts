import { localDate } from "../../core/dates";
import type { NotificationResult } from "../../main/standard-notification";
import type { CandidateV2 } from "../../shared/coach";
import type {
  ValidationContext,
  ValidationRuntime,
} from "../validation-runtime";
export class StorageChecks {
  private readonly runtime: Pick<ValidationRuntime, "quitResponse">;
  private readonly noticeResults: NotificationResult[];

  constructor(
    runtime: Pick<ValidationRuntime, "quitResponse">,
    noticeResults: NotificationResult[],
  ) {
    this.runtime = runtime;
    this.noticeResults = noticeResults;
  }

  async verifyNotifications(context: ValidationContext, sample: CandidateV2) {
    const { coach, observer, stopObservation } = context;
    await stopObservation();
    const generation = await observer.start();
    coach.begin(generation);
    coach.pauseNotifications(false);
    const before = mouseCount(coach);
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
    if (mouseCount(coach) !== before + 3)
      throw new Error("standard-notification-fixture");
    if (!noticesDelivered(results))
      throw new Error("standard-notification-fixture");
  }

  async verifyPendingExit(context: ValidationContext) {
    const { coach, repository, window, quit, command } = context;
    window.show();
    const save = repository.saveSettings.bind(repository);
    repository.saveSettings = async () => {
      throw new Error("fixture quit settings failure");
    };
    this.runtime.quitResponse = 0;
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
      this.runtime.quitResponse = null;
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

function mouseCount(coach: ValidationContext["coach"]) {
  return coach.snapshot().counts[localDate()]?.W03?.mouse ?? 0;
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
