import type { OperationId, Settings } from "./coach.ts";
export type { LearningState } from "./coach.ts";
import type { LearningState } from "./coach.ts";
import { operationRegistry } from "./operation-registry.ts";

export function isLearningState(value: unknown): value is LearningState {
  return value === "learning" || value === "mastered" || value === "excluded";
}
export function learningState(
  settings: Settings,
  id: OperationId,
): LearningState {
  return (
    settings.states?.[id] ??
    (settings.muted.includes(id) ? "excluded" : "learning")
  );
}
export function withLearningState(
  settings: Settings,
  id: OperationId,
  state: LearningState,
): Settings {
  return {
    ...settings,
    states: { ...settings.states, [id]: state },
    muted:
      state === "learning"
        ? settings.muted.filter((value) => value !== id)
        : [...new Set([...settings.muted, id])],
  };
}
export const learningOperations: {
  id: OperationId;
  label: string;
  keys: string[];
  hint?: string;
  availability: "preparing";
}[] = operationRegistry.map((operation) => ({
  ...operation,
  keys: [...operation.keys],
  availability: "preparing",
}));
export type LearningRow = {
  id: OperationId;
  state: LearningState;
  mouse: number | null;
  key: number | null;
  total: number | null;
  rate: number | null;
};
export type LearningReadModel = {
  from: string;
  to: string;
  revision: number;
  rows: LearningRow[];
};
