import type { OperationId, Settings } from "./coach.ts";
export type { LearningState } from "./coach.ts";
import type { LearningState } from "./coach.ts";
import { standardAppLaunches } from "./standard-app-launch.ts";

export const learningGroups = [
  { label: "起動・切り替え", icon: "imgCategoryIcon" },
  { label: "最大化・最小化", icon: "imgCategoryIcon1" },
  { label: "配置・移動", icon: "imgCategoryIcon2" },
  { label: "画面の整理", icon: "imgCategoryIcon3" },
] as const;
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
// Static keycaps describe the intended shortcut, never detector evidence.
export const learningOperations: {
  id: OperationId;
  group: number;
  label: string;
  keys: string[];
  hint?: string;
  availability: "preparing";
}[] = [
  {
    id: "W12",
    group: 0,
    label: "タスクバーのアプリを開く",
    keys: ["Win", "1–9"],
    availability: "preparing",
  },
  {
    id: "W01",
    group: 0,
    label: "ウィンドウを切り替える",
    keys: ["Alt", "Tab"],
    availability: "preparing",
  },
  ...Object.values(standardAppLaunches).map(({ id, label, keys }) => ({
    id,
    group: 0,
    label,
    keys: [...keys],
    availability: "preparing" as const,
  })),
  {
    id: "W03",
    group: 1,
    label: "ウィンドウを最大化する",
    keys: ["Win", "↑"],
    availability: "preparing",
  },
  {
    id: "W04",
    group: 1,
    label: "最大化解除・最小化",
    keys: ["Win", "↓"],
    hint: "同じウィンドウで必要に応じて繰り返す",
    availability: "preparing",
  },
  {
    id: "W06",
    group: 2,
    label: "左右半分に配置する",
    keys: ["Win", "← / →"],
    availability: "preparing",
  },
  {
    id: "W07",
    group: 2,
    label: "画面の四隅に配置する",
    keys: ["Win", "方向キー"],
    hint: "Winを押したまま ← / →、続けて ↑ / ↓",
    availability: "preparing",
  },
  {
    id: "W02",
    group: 2,
    label: "別画面に移動する",
    keys: ["Win", "Shift", "← / →"],
    availability: "preparing",
  },
  {
    id: "W11",
    group: 3,
    label: "ウィンドウを閉じる",
    keys: ["Alt", "F4"],
    availability: "preparing",
  },
];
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
