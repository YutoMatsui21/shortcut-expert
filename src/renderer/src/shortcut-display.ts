import type { OperationId } from "../../shared/coach.ts";
import { learningOperations } from "../../shared/learning.ts";

// Registry order breaks ties in records, and its labels are used in notifications.
const displayLabels: Partial<Record<OperationId, string>> = {
  W18: "新しいウィンドウを開く",
  W12: "タスクバーからアプリを開く",
  W01: "切り替え",
  W03: "最大化",
  W06: "左右半分に配置",
  W07: "四隅に配置",
  W02: "別画面に移動",
  W11: "閉じる",
};

export const displayOperations = learningOperations.map((operation) => ({
  ...operation,
  label: displayLabels[operation.id] ?? operation.label,
}));

function operations(...ids: OperationId[]) {
  return ids.map((id) =>
    displayOperations.find((operation) => operation.id === id)!,
  );
}

export const learningGroups = [
  {
    label: "アプリ操作",
    icon: "imgCategoryIcon",
    operations: operations("W12", "W18", "W15", "W16", "W17"),
  },
  {
    label: "ウィンドウ操作",
    icon: "imgCategoryIcon1",
    operations: operations("W01", "W03", "W04", "W06", "W07", "W02", "W11"),
  },
] as const;
