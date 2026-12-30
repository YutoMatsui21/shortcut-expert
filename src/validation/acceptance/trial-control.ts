import { readFile, writeFile, rename } from "node:fs/promises";
import { join } from "node:path";
import type {
  Snapshot,
  OperationId,
  ObserverCandidate,
  ShortcutNoticeItem,
} from "../../shared/coach.ts";
import {
  windowDiagnosticKeys,
  type WindowDiagnosticCounts,
} from "../../shared/window-diagnostics.ts";

async function readControlFile(directory: string, filename: string) {
  try {
    return await readFile(join(directory, filename), "utf8");
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") return undefined;
    throw error;
  }
}

function isArmRequest(
  request: { sequence: unknown; action: unknown },
  sequence: number,
) {
  return request.sequence === sequence && request.action === "arm";
}

type Start = (paused: boolean) => Promise<void>;
type ManualTrials = {
  readonly armed: boolean;
  candidate(value: ObserverCandidate): void;
  observe(snapshot: Snapshot): void;
  expire(): void;
  arm(plan: unknown): Promise<void>;
  readonly results: object[];
  finish(completed: boolean, confirmation?: unknown): Promise<void>;
  noticeRequested(
    operation: OperationId,
    shortcut?: string,
    items?: ShortcutNoticeItem[],
  ): void;
  nativeDiagnostics?(counts: WindowDiagnosticCounts): void;
};
export function runTrialControl(
  directory: string,
  deps: { start: Start; stop(): Promise<void> },
  quit: () => Promise<void>,
  name: string,
  create: (start: Start) => ManualTrials,
  { countdown = false, numberedStatus = false } = {},
) {
  let sequence = 0,
    busy = false,
    expired = false;
  const trials = create(async (paused) => {
    if (countdown) {
      // Source selection happens with hooks OFF. The tool-window panel itself is ineligible for W01.
      await new Promise((resolve) => setTimeout(resolve, 4000));
      const latest = JSON.parse(
        await readFile(join(directory, "control.json"), "utf8"),
      );
      if (expired || !isArmRequest(latest, sequence))
        throw new Error("arming-cancelled");
    }
    await deps.start(paused);
  });
  let deadline: NodeJS.Timeout | undefined;
  let trialRetry: NodeJS.Timeout | undefined,
    shutdownRetry: NodeJS.Timeout | undefined;
  let lastPublished = -1;
  const statusMetadata = (error?: unknown) => {
    if (!numberedStatus) return {};
    return {
      diagnosticKeys: sequence === 0 ? windowDiagnosticKeys : undefined,
      errorReason: error === undefined ? undefined : controlErrorReason(error),
    };
  };
  const status = async (error?: unknown) => {
    if (numberedStatus && lastPublished === sequence) return;
    const filename = numberedStatus ? `status-${sequence}.json` : "status.json";
    const text = JSON.stringify({
      sequence,
      state: trials.armed ? "ARMED" : expired ? "CLOSED" : "IDLE",
      error: error !== undefined,
      ...statusMetadata(error),
      results: trials.results,
      visibleNotification:
        "unverified; API requests are not visible OS delivery",
    });
    await writeFile(join(directory, "status.tmp"), text);
    await rename(join(directory, "status.tmp"), join(directory, filename));
    lastPublished = sequence;
  };
  const settle = async (completed: boolean, confirmation?: unknown) => {
    clearTimeout(deadline);
    clearTimeout(trialRetry);
    await trials.finish(completed, confirmation);
  };
  const finish = async (completed: boolean, confirmation?: unknown) => {
    await settle(completed, confirmation);
    await status();
  };
  const timer = setInterval(async () => {
    if (busy || expired) return;
    busy = true;
    const nextSequence = sequence + 1;
    try {
      const filename = numberedStatus
        ? `control-${nextSequence}.json`
        : "control.json";
      const raw = await readControlFile(directory, filename);
      if (raw === undefined) return;
      if (raw.length > 2048) throw new Error("invalid-control");
      const request = JSON.parse(raw);
      if (numberedStatus && request.sequence !== nextSequence)
        throw new Error("invalid-control");
      if (
        !Number.isSafeInteger(request.sequence) ||
        request.sequence <= sequence
      )
        return;
      sequence = request.sequence;
      await dispatch(request);
    } catch (error) {
      if (numberedStatus) sequence = nextSequence;
      await deps.stop();
      await settle(false);
      await status(error ?? "unknown");
    } finally {
      busy = false;
    }
  }, 150);
  async function dispatch(request: {
    action: unknown;
    plan?: unknown;
    confirmation?: unknown;
  }) {
    switch (request.action) {
      case "arm":
        await arm(request.plan);
        return;
      case "finish":
      case "cancel":
        await finish(request.action === "finish", request.confirmation);
        return;
      case "end":
        if (numberedStatus) await settle(false);
        else await finish(false);
        expired = true;
        await status();
        await quit();
        return;
      default:
        throw new Error("invalid-action");
    }
  }

  async function arm(plan: unknown) {
    await trials.arm(plan);
    deadline = setTimeout(() => {
      trials.expire();
      void deps.stop().catch(() => {});
      void queueFinish();
    }, 45_000);
    await status();
  }

  async function queueFinish(end = false) {
    if (busy) {
      if (end)
        shutdownRetry = setTimeout(() => {
          void queueFinish(true);
        }, 100);
      else
        trialRetry = setTimeout(() => {
          void queueFinish(false);
        }, 100);
      return;
    }
    busy = true;
    try {
      if (numberedStatus) await settle(false);
      else await finish(false);
      if (end) await quit();
    } finally {
      busy = false;
    }
  }
  const sessionDeadline = setTimeout(() => {
    expired = true;
    trials.expire();
    clearInterval(timer);
    clearTimeout(deadline);
    void deps.stop().catch(() => {});
    void queueFinish(true);
  }, 20 * 60_000);
  void status();
  console.log(
    name +
      "_NATURAL_READY observation stopped; arm in operator panel; 45s trial deadline",
  );
  return {
    candidate: (value: ObserverCandidate) => trials.candidate(value),
    observe: (snapshot: Snapshot) => trials.observe(snapshot),
    noticeRequested: (
      operation: OperationId,
      shortcut?: string,
      items?: ShortcutNoticeItem[],
    ) => trials.noticeRequested(operation, shortcut, items),
    nativeDiagnostics: (counts: WindowDiagnosticCounts) =>
      trials.nativeDiagnostics?.(counts),
    dispose: () => {
      clearInterval(timer);
      clearTimeout(deadline);
      clearTimeout(trialRetry);
      clearTimeout(shutdownRetry);
      clearTimeout(sessionDeadline);
    },
  };
}

function controlErrorReason(error: unknown): string {
  if (!(error instanceof Error)) return "control-error";
  const code = "code" in error ? error.code : undefined;
  return (
    ["EBUSY", "EPERM", "EACCES", "EEXIST"].find((value) => value === code) ??
    "control-error"
  );
}
