import { classifyGesture } from "../../core/detector.ts";
import { taskbarCandidateSlot } from "../../main/taskbar-candidate.ts";
import type {
  Snapshot,
  OperationId,
  LearningState,
  ObserverCandidate,
  ShortcutNoticeItem,
  Counts,
} from "../../shared/coach.ts";
import { learningOperations, learningState } from "../../shared/learning.ts";
import type { WindowDiagnosticCounts } from "../../shared/window-diagnostics.ts";
import type { FinalCase } from "./final-input-cases.ts";
import {
  finalCandidateDiagnostics,
  type FinalDiagnosticKey,
} from "./final-input-diagnostics.ts";
import {
  readFinalPlan,
  readConfirmation,
  type Plan,
  type Confirmation,
} from "./final-input-plan.ts";

type Deps = {
  snapshot(): Snapshot;
  start(paused: boolean): Promise<void>;
  stop(): Promise<void>;
  idle(): Promise<void>;
  configure(states: Partial<Record<OperationId, LearningState>>): Promise<void>;
  date(): string;
  now?(): number;
};
type Result = Plan & {
  trial: number;
  valid: boolean;
  completed: boolean;
  expired: boolean;
  interrupted: boolean;
  counts: Counts;
  slotMatched: boolean;
  dateChanged: boolean;
  diagnostics: Partial<Record<FinalDiagnosticKey, number>>;
  nativeDiagnostics: WindowDiagnosticCounts | null;
  recordsPassed: boolean;
  notificationRequests: number;
  notificationRequestPassed: boolean;
  notificationOperations: Partial<Record<OperationId, number>>;
  candidates: number;
  classified: Partial<Record<OperationId, number>>;
  equivalence: Confirmation["equivalence"];
  operatorResult: Confirmation["result"];
  visibleNotification: Confirmation["notification"];
};
const operationIds = Array.from(
  { length: 14 },
  (_, i) => `W${String(i + 1).padStart(2, "0")}`,
) as OperationId[];
function differences(before: Counts, after: Counts): Counts {
  const result: Counts = {};
  for (const day of new Set([...Object.keys(before), ...Object.keys(after)])) {
    const changes = dailyDifferences(before[day], after[day]);
    if (Object.keys(changes).length) result[day] = changes;
  }
  return result;
}

function dailyDifferences(
  before: Counts[string] | undefined,
  after: Counts[string] | undefined,
) {
  const changes: Counts[string] = {};
  for (const op of operationIds) {
    const { mouse, key } = countDifference(before?.[op], after?.[op]);
    if (mouse || key) changes[op] = { mouse, key };
  }
  return changes;
}

function countDifference(
  before: Counts[string][OperationId],
  after: Counts[string][OperationId],
) {
  return {
    mouse: (after?.mouse ?? 0) - (before?.mouse ?? 0),
    key: (after?.key ?? 0) - (before?.key ?? 0),
  };
}
type ActiveTrial = {
  plan: Plan;
  definition: FinalCase;
  before: Counts;
  day: string;
  expires: number;
  expired: boolean;
  interrupted: boolean;
  tracking: boolean;
  states: Partial<Record<OperationId, LearningState>>;
  requests: number;
  noticeMatch: boolean;
  notificationOperations: Partial<Record<OperationId, number>>;
  candidates: number;
  slotMatched: boolean;
  classified: Partial<Record<OperationId, number>>;
  diagnostics: Partial<Record<FinalDiagnosticKey, number>>;
  nativeDiagnostics: WindowDiagnosticCounts | null;
};

function trialLearningStates(plan: Plan, definition: FinalCase) {
  const states = Object.fromEntries(
    learningOperations.map((op) => [op.id, "learning"]),
  ) as Partial<Record<OperationId, LearningState>>;
  if (definition.records[0]) states[definition.records[0]] = plan.state;
  if (definition.records[1])
    states[definition.records[1]] = plan.secondaryState;
  return states;
}

function unexpectedSlot(
  trial: ActiveTrial,
  operation: OperationId,
  candidate: ObserverCandidate,
) {
  return (
    operation === "W12" &&
    trial.definition.records.includes("W12") &&
    taskbarCandidateSlot(candidate) !== trial.plan.slot
  );
}

function confirmedSlot(trial: ActiveTrial) {
  return (
    trial.slotMatched &&
    (!needsSlotEvidence(trial) || (trial.classified.W12 ?? 0) > 0)
  );
}

function needsSlotEvidence(trial: ActiveTrial) {
  return trial.definition.records.includes("W12") && !trial.plan.stopped;
}

function unsettledSnapshot(snapshot: Snapshot) {
  return snapshot.error || snapshot.pendingSave;
}

function trialInterrupted(trial: ActiveTrial, snapshot: Snapshot) {
  return (
    snapshot.observing === trial.plan.stopped ||
    unsettledSnapshot(snapshot) ||
    learningChanged(trial, snapshot) ||
    noticePauseChanged(trial.plan, snapshot)
  );
}

function noticePauseChanged(plan: Plan, snapshot: Snapshot) {
  return !plan.stopped && snapshot.notificationsPaused !== plan.paused;
}

function learningChanged(trial: ActiveTrial, snapshot: Snapshot) {
  return Object.entries(trial.states).some(
    ([op, state]) =>
      learningState(snapshot.settings, op as OperationId) !== state,
  );
}

type Notice = Pick<ShortcutNoticeItem, "operation" | "shortcut">;
function noticesMatch(actual: Notice[], expected: Notice[]) {
  return (
    actual.length === expected.length &&
    actual.every((item, i) => sameNotice(item, expected[i]))
  );
}

function sameNotice(actual: Notice, expected: Notice | undefined) {
  return (
    actual.operation === expected?.operation &&
    actual.shortcut === expected?.shortcut
  );
}

function countNotice(trial: ActiveTrial, operation: OperationId) {
  if (operationIds.includes(operation))
    trial.notificationOperations[operation] = Math.min(
      1000,
      (trial.notificationOperations[operation] ?? 0) + 1,
    );
}

function validTrial(
  trial: ActiveTrial,
  completed: boolean,
  snapshot: Snapshot,
) {
  return (
    completed &&
    !trial.expired &&
    !trial.interrupted &&
    !unsettledSnapshot(snapshot) &&
    !snapshot.observing
  );
}

function expectedRecords(trial: ActiveTrial): Counts {
  const expected: Counts = {};
  const { origin, records } = trial.definition;
  if (trial.plan.stopped || origin === "negative") return expected;
  for (const op of records)
    (expected[trial.day] ??= {})[op] = {
      mouse: origin === "mouse" ? 1 : 0,
      key: origin === "key" ? 1 : 0,
    };
  return expected;
}

function recordsMatch(counts: Counts, expected: Counts) {
  return (
    Object.keys(counts).length === Object.keys(expected).length &&
    Object.entries(expected).every(([day, ops]) =>
      dailyRecordsMatch(counts[day], ops),
    )
  );
}

function dailyRecordsMatch(
  actual: Counts[string] | undefined,
  expected: Counts[string],
) {
  return (
    Object.keys(expected).length === Object.keys(actual ?? {}).length &&
    Object.entries(expected).every(([op, value]) => {
      const found = actual?.[op as OperationId];
      return value!.mouse === found?.mouse && value!.key === found?.key;
    })
  );
}

function operatorConfirmation(confirmation: Confirmation | null) {
  return {
    equivalence: confirmation?.equivalence ?? "not-tested",
    operatorResult: confirmation?.result ?? "not-observed",
    visibleNotification: confirmation?.notification ?? "not-seen",
  } as const;
}

// Fixed case IDs and bounded aggregate counts only. No raw candidate, HWND, input trace or title is retained.
export class FinalInputTrials {
  readonly results: Result[] = [];
  private deps: Deps;
  private readonly automation: boolean;
  private active: ActiveTrial | null = null;
  constructor(deps: Deps, automation = false) {
    this.deps = deps;
    this.automation = automation;
  }
  get armed() {
    return this.active !== null;
  }
  private now() {
    return this.deps.now?.() ?? performance.now();
  }
  expire() {
    if (this.active) this.active.expired = true;
  }
  nativeDiagnostics(counts: WindowDiagnosticCounts) {
    if (this.active && !this.active.plan.stopped)
      this.active.nativeDiagnostics = { ...counts };
  }
  candidate(value: ObserverCandidate) {
    const trial = this.active;
    if (!trial?.tracking) return;
    trial.candidates = Math.min(1000, trial.candidates + 1);
    for (const key of finalCandidateDiagnostics(value))
      trial.diagnostics[key] = Math.min(
        1000,
        (trial.diagnostics[key] ?? 0) + 1,
      );
    for (const item of classifyGesture(value)) {
      trial.classified[item.operation] = Math.min(
        1000,
        (trial.classified[item.operation] ?? 0) + 1,
      );
      if (unexpectedSlot(trial, item.operation, value))
        trial.slotMatched = false;
    }
  }
  observe(snapshot: Snapshot) {
    const trial = this.active;
    if (!trial?.tracking) return;
    if (trialInterrupted(trial, snapshot)) trial.interrupted = true;
  }
  private expectedNotices(trial: ActiveTrial) {
    return trial.plan.paused || trial.plan.stopped
      ? []
      : trial.definition.notices
          .filter((item) => trial.states[item.operation] === "learning")
          .map((item) => ({
            operation: item.operation,
            shortcut:
              item.shortcut === "slot"
                ? `Win + ${trial.plan.slot === 10 ? 0 : trial.plan.slot}`
                : item.shortcut,
          }));
  }
  noticeRequested(
    operation: OperationId,
    shortcut = "",
    items?: ShortcutNoticeItem[],
  ) {
    const trial = this.active;
    if (!trial?.tracking) return;
    trial.requests = Math.min(1000, trial.requests + 1);
    const expected = this.expectedNotices(trial),
      actual = items ?? [{ operation, label: "", shortcut }];
    if (!noticesMatch(actual, expected)) trial.noticeMatch = false;
    for (const item of actual) countNotice(trial, item.operation);
  }
  async arm(value: unknown) {
    if (this.active || this.results.length >= 200)
      throw new Error("invalid-plan");
    const { plan, definition } = readFinalPlan(value, this.automation);
    await this.deps.stop();
    await this.deps.idle();
    const states = trialLearningStates(plan, definition);
    await this.deps.configure(states);
    const snapshot = this.deps.snapshot();
    if (unsettledSnapshot(snapshot) || snapshot.observing)
      throw new Error("product-error");
    this.active = {
      plan,
      definition,
      before: structuredClone(snapshot.counts),
      day: this.deps.date(),
      expires: 0,
      expired: false,
      interrupted: false,
      tracking: false,
      states,
      requests: 0,
      noticeMatch: true,
      notificationOperations: {},
      candidates: 0,
      slotMatched: true,
      classified: {},
      diagnostics: {},
      nativeDiagnostics: null,
    };
    await this.startTracking(plan);
  }

  private async startTracking(plan: Plan) {
    try {
      if (!plan.stopped) await this.deps.start(plan.paused);
      this.checkObservation(plan);
      this.active!.expires = this.now() + 45_000;
      this.active!.tracking = true;
    } catch (error) {
      this.active = null;
      await this.deps.stop();
      throw error;
    }
  }
  private noticeCountMatches(trial: ActiveTrial) {
    return (
      trial.noticeMatch &&
      trial.requests === (this.expectedNotices(trial).length ? 1 : 0)
    );
  }
  private checkObservation(plan: Plan) {
    if (
      this.deps.snapshot().observing === plan.stopped ||
      this.deps.snapshot().error
    )
      throw new Error("observation-state");
  }
  async finish(completed: boolean, value?: unknown) {
    const trial = this.active;
    if (!trial) return;
    const confirmation = readConfirmation(value);
    trial.expired ||= this.now() >= trial.expires;
    this.observe(this.deps.snapshot());
    trial.tracking = false;
    await this.deps.stop();
    await this.deps.idle();
    const snapshot = this.deps.snapshot(),
      counts = differences(trial.before, snapshot.counts);
    const dateChanged = this.deps.date() !== trial.day;
    const slotMatched = confirmedSlot(trial);
    const valid =
      !!confirmation && !dateChanged && validTrial(trial, completed, snapshot);
    const recordMatch = recordsMatch(counts, expectedRecords(trial));
    this.results.push({
      trial: this.results.length + 1,
      ...trial.plan,
      valid,
      completed,
      expired: trial.expired,
      interrupted: trial.interrupted,
      counts,
      slotMatched,
      dateChanged,
      recordsPassed: valid && recordMatch && slotMatched,
      notificationRequests: trial.requests,
      notificationRequestPassed: valid && this.noticeCountMatches(trial),
      notificationOperations: trial.notificationOperations,
      candidates: trial.candidates,
      classified: trial.classified,
      diagnostics: trial.diagnostics,
      nativeDiagnostics: trial.nativeDiagnostics,
      ...operatorConfirmation(confirmation),
    });
    this.active = null;
  }
}
