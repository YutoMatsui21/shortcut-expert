import { classifyGesture } from "../../core/detector.ts";
import type {
  Snapshot,
  LearningState,
  OperationId,
  ObserverCandidate,
} from "../../shared/coach.ts";
import { learningState } from "../../shared/learning.ts";
import { runTrialControl } from "./trial-control.ts";
export { runTrialControl } from "./trial-control.ts";
import { taskbarCandidateSlot } from "../../main/taskbar-candidate.ts";

type Plan = {
  kind: "mouse" | "key" | "negative";
  application: "standard" | "chrome";
  state: LearningState;
  paused: boolean;
  slot?: number;
  scenario?: string;
};
type NaturalOperation = "W01" | "W08" | "W12";
const switchScenarios = [
  "direct",
  "alt-tab",
  "multi-tab",
  "escape",
  "return",
  "same-window",
  "program",
  "taskbar-click",
  "win-digit",
  "switcher-mouse",
  "owner",
  "edge-tab",
];
type Deps = {
  snapshot(): Snapshot;
  start(paused: boolean): Promise<void>;
  stop(): Promise<void>;
  idle(): Promise<void>;
  configure(state: LearningState): Promise<void>;
  now?(): number;
};
const total = (snapshot: Snapshot, operation: NaturalOperation) =>
  Object.values(snapshot.counts).reduce(
    (sum, day) => ({
      mouse: sum.mouse + (day[operation]?.mouse ?? 0),
      key: sum.key + (day[operation]?.key ?? 0),
    }),
    { mouse: 0, key: 0 },
  );
type ActiveTrial = {
  plan: Plan;
  before: ReturnType<typeof total>;
  requests: number;
  wrongShortcut: boolean;
  wrongSlot: boolean;
  beforeW01: number;
  tracking: boolean;
  beforeW12: ReturnType<typeof total>;
  interrupted: boolean;
  expired: boolean;
  expires: number;
};

function readPlan(value: unknown, operation: NaturalOperation): Plan {
  if (typeof value !== "object" || !value) throw new Error("invalid-plan");
  const p = value as Record<string, unknown>;
  if (!validPlanFields(p)) throw new Error("invalid-plan");
  return {
    kind: p.kind as Plan["kind"],
    application: p.application as Plan["application"],
    state: p.state as LearningState,
    paused: p.paused as boolean,
    ...operationPlan(operation, p),
  };
}

function operationPlan(
  operation: NaturalOperation,
  plan: Record<string, unknown>,
) {
  switch (operation) {
    case "W12":
      return { slot: readTaskbarSlot(plan) };
    case "W01":
      return { scenario: readSwitchScenario(plan) };
    default:
      return {};
  }
}

function readTaskbarSlot(plan: Record<string, unknown>) {
  if (!validTaskbarSlot(plan)) throw new Error("invalid-slot");
  return Number(plan.slot);
}

function readSwitchScenario(plan: Record<string, unknown>) {
  if (!validSwitchScenario(plan)) throw new Error("invalid-scenario");
  return plan.scenario as string;
}

function allowedString(value: unknown, allowed: string[]) {
  return typeof value === "string" && allowed.includes(value);
}

function validPlanFields(p: Record<string, unknown>) {
  return (
    allowedString(p.kind, ["mouse", "key", "negative"]) &&
    allowedString(p.application, ["standard", "chrome"]) &&
    allowedString(p.state, ["learning", "mastered", "excluded"]) &&
    typeof p.paused === "boolean"
  );
}

function validTaskbarSlot(p: Record<string, unknown>) {
  if (!Number.isInteger(p.slot)) return false;
  if (p.kind === "negative") return p.slot === 0;
  return Number(p.slot) >= 1 && Number(p.slot) <= 10;
}

function validSwitchScenario(p: Record<string, unknown>) {
  const scenario = p.scenario;
  if (!allowedString(scenario, switchScenarios)) return false;
  if (p.kind === "mouse") return scenario === "direct";
  const keyScenario = scenario === "alt-tab" || scenario === "multi-tab";
  return p.kind === "key" ? keyScenario : scenario !== "direct" && !keyScenario;
}

function taskbarShortcut(slot: number | undefined) {
  return `Win + ${slot === 10 ? 0 : slot}`;
}

function wrongTaskbarSlot(value: ObserverCandidate, slot: number | undefined) {
  return (
    classifyGesture(value).some((item) => item.operation === "W12") &&
    taskbarCandidateSlot(value) !== slot
  );
}

function observationInterrupted(snapshot: Snapshot) {
  return !snapshot.observing || snapshot.error || snapshot.pendingSave;
}

type OperationCounts = ReturnType<typeof total>;

function delta(before: OperationCounts, after: OperationCounts) {
  return { mouse: after.mouse - before.mouse, key: after.key - before.key };
}

function windowSwitchTotal(snapshot: Snapshot) {
  return Object.values(snapshot.counts).reduce(
    (sum, day) => sum + (day.W01?.mouse ?? 0) + (day.W01?.key ?? 0),
    0,
  );
}

function countsMatch(counts: OperationCounts, mouse: boolean, key: boolean) {
  return counts.mouse === Number(mouse) && counts.key === Number(key);
}

function validResult(
  trial: ActiveTrial,
  completed: boolean,
  snapshot: Snapshot,
  operation: NaturalOperation,
) {
  return (
    completed &&
    !trial.expired &&
    !trial.interrupted &&
    settled(snapshot) &&
    learningState(snapshot.settings, operation) === trial.plan.state &&
    snapshot.notificationsPaused === trial.plan.paused
  );
}

function settled(snapshot: Snapshot) {
  return !snapshot.error && !snapshot.pendingSave && !snapshot.observing;
}

function noticeMatches(trial: ActiveTrial) {
  const { kind, state, paused } = trial.plan;
  const expectsNotice = kind === "mouse" && state === "learning" && !paused;
  return !trial.wrongShortcut && trial.requests === Number(expectsNotice);
}

function switchResult(
  trial: ActiveTrial,
  w12Counts: OperationCounts,
  valid: boolean,
) {
  const { scenario } = trial.plan;
  return {
    w12Counts,
    coexistencePassed:
      valid &&
      countsMatch(
        w12Counts,
        scenario === "taskbar-click",
        scenario === "win-digit",
      ),
  };
}

function taskbarResult(trial: ActiveTrial, snapshot: Snapshot) {
  return {
    wrongShortcut: trial.wrongShortcut,
    slotMatched: !trial.wrongSlot,
    w01Delta: windowSwitchTotal(snapshot) - trial.beforeW01,
  };
}

export class NaturalInputTrials {
  private active: ActiveTrial | null = null;
  readonly results: object[] = [];
  get armed() {
    return this.active !== null;
  }
  private deps: Deps;
  private operation: NaturalOperation;
  constructor(deps: Deps, operation: NaturalOperation = "W08") {
    this.deps = deps;
    this.operation = operation;
  }
  noticeRequested(operation: OperationId, shortcut?: string) {
    const trial = this.active;
    if (operation !== this.operation || !trial) return;
    trial.requests++;
    if (
      this.operation === "W12" &&
      shortcut !== taskbarShortcut(trial.plan.slot)
    )
      trial.wrongShortcut = true;
    if (this.operation === "W01" && shortcut !== "Alt + Tab")
      trial.wrongShortcut = true;
  }
  candidate(value: ObserverCandidate) {
    const trial = this.active;
    if (!trial || this.operation !== "W12") return;
    if (wrongTaskbarSlot(value, trial.plan.slot)) trial.wrongSlot = true;
  }
  observe(snapshot: Snapshot) {
    if (this.active?.tracking && observationInterrupted(snapshot))
      this.active.interrupted = true;
  }
  expire() {
    if (this.active) this.active.expired = true;
  }
  private now() {
    return this.deps.now?.() ?? performance.now();
  }
  async arm(value: unknown) {
    if (this.active) throw new Error("invalid-plan");
    const plan = readPlan(value, this.operation);
    await this.deps.stop();
    await this.deps.idle();
    await this.deps.configure(plan.state);
    if (this.deps.snapshot().error || this.deps.snapshot().pendingSave)
      throw new Error("product-error");
    this.active = {
      plan,
      before: total(this.deps.snapshot(), this.operation),
      requests: 0,
      beforeW12: total(this.deps.snapshot(), "W12"),
      wrongShortcut: false,
      wrongSlot: false,
      beforeW01: windowSwitchTotal(this.deps.snapshot()),
      tracking: false,
      interrupted: false,
      expired: false,
      expires: 0,
    };
    await this.startTracking(plan.paused);
  }

  private async startTracking(paused: boolean) {
    try {
      await this.deps.start(paused);
      if (!this.deps.snapshot().observing || this.deps.snapshot().error)
        throw new Error("observation-not-started");
      this.active!.tracking = true;
      this.active!.expires = this.now() + 45_000;
    } catch (error) {
      this.active = null;
      await this.deps.stop();
      throw error;
    }
  }
  async finish(completed: boolean) {
    const trial = this.active;
    if (!trial) return;
    trial.expired ||= this.now() >= trial.expires;
    trial.tracking = false;
    await this.deps.stop();
    await this.deps.idle();
    const snapshot = this.deps.snapshot(),
      after = total(snapshot, this.operation);
    this.active = null;
    const counts = delta(trial.before, after);
    const valid = validResult(trial, completed, snapshot, this.operation);
    const detectorPassed =
      valid &&
      countsMatch(
        counts,
        trial.plan.kind === "mouse",
        trial.plan.kind === "key",
      );
    const w12Counts = delta(trial.beforeW12, total(snapshot, "W12"));
    this.results.push({
      trial: this.results.length + 1,
      ...trial.plan,
      completed,
      valid,
      interrupted: trial.interrupted,
      expired: trial.expired,
      counts,
      notificationRequests: trial.requests,
      detectorPassed,
      notificationRequestPassed: valid && noticeMatches(trial),
      ...(this.operation === "W01"
        ? switchResult(trial, w12Counts, valid)
        : {}),
      ...(this.operation === "W12" ? taskbarResult(trial, snapshot) : {}),
    });
  }
}

// Opt-in operator control only. Normal execution never reads these files or collects trial results.
export function runNaturalInputAcceptance(
  directory: string,
  deps: Deps,
  quit: () => Promise<void>,
  operation: NaturalOperation = "W08",
) {
  return runTrialControl(
    directory,
    deps,
    quit,
    operation,
    (start) => new NaturalInputTrials({ ...deps, start }, operation),
    { countdown: operation === "W01" },
  );
}
