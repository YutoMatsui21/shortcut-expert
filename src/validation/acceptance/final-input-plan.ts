import type { LearningState } from "../../shared/coach.ts";
import { isLearningState } from "../../shared/learning.ts";
import { automationInputCases, finalInputCases } from "./final-input-cases.ts";

export type Plan = {
  caseId: string;
  application: "standard" | "chrome" | "edge" | "external";
  state: LearningState;
  secondaryState: LearningState;
  paused: boolean;
  stopped: boolean;
  slot: number;
};
export type Confirmation = {
  result: "matched" | "different" | "not-observed";
  notification: "matched" | "different" | "not-seen" | "not-expected";
  equivalence: "matched" | "different" | "not-tested";
};
function isRecord(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === "object";
}

function readCase(plan: Record<string, unknown>, automation: boolean) {
  const matches = (item: { id: string }) => item.id === plan.caseId;
  const definition =
    finalInputCases.find(matches) ??
    (automation ? automationInputCases.find(matches) : undefined);
  if (!definition || !hasPlanFields(plan)) throw new Error("invalid-plan");
  return definition;
}

export function readFinalPlan(value: unknown, automation = false) {
  if (!isRecord(value)) throw new Error("invalid-plan");
  const p = value;
  const definition = readCase(p, automation);
  const { state, secondaryState } = learningStates(p);
  const { paused, stopped } = observationSettings(p);
  if (!validSlot(p.slot)) throw new Error("invalid-plan");
  const plan: Plan = {
    caseId: definition.id,
    application: p.application as Plan["application"],
    state,
    secondaryState,
    paused,
    stopped,
    slot: Number(p.slot),
  };
  return { plan, definition };
}

function learningStates(p: Record<string, unknown>) {
  const { state, secondaryState } = p;
  if (!isLearningState(state) || !isLearningState(secondaryState))
    throw new Error("invalid-plan");
  return { state, secondaryState };
}

function observationSettings(p: Record<string, unknown>) {
  const { paused, stopped } = p;
  if (typeof paused !== "boolean" || typeof stopped !== "boolean")
    throw new Error("invalid-plan");
  return { paused, stopped };
}

function hasPlanFields(p: Record<string, unknown>) {
  const fields = [
    "caseId",
    "application",
    "state",
    "secondaryState",
    "paused",
    "stopped",
    "slot",
  ];
  return (
    Object.keys(p).every((key) => fields.includes(key)) &&
    ["standard", "chrome", "edge", "external"].includes(String(p.application))
  );
}

function validSlot(slot: unknown) {
  return Number.isInteger(slot) && Number(slot) >= 1 && Number(slot) <= 10;
}

export function readConfirmation(value: unknown): Confirmation | null {
  if (!isRecord(value) || !validConfirmation(value)) return null;
  return value;
}
function validConfirmation(c: Record<string, unknown>): c is Confirmation {
  return (
    Object.keys(c).every((key) =>
      ["result", "notification", "equivalence"].includes(key),
    ) &&
    ["matched", "different", "not-observed"].includes(String(c.result)) &&
    ["matched", "different", "not-seen", "not-expected"].includes(
      String(c.notification),
    ) &&
    ["matched", "different", "not-tested"].includes(String(c.equivalence))
  );
}
