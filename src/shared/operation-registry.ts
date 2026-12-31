// Registration order breaks ties in records. Keycaps are not detector evidence.
export const operationRegistry = [
  {
    id: "W12",
    label: "タスクバーのアプリを開く",
    keys: ["Win", "1–9"],
  },
  {
    id: "W18",
    label: "新しいウィンドウを開く",
    keys: ["Win", "Shift", "1–9 / 0"],
  },
  {
    id: "W01",
    label: "ウィンドウを切り替える",
    keys: ["Alt", "Tab"],
  },
  {
    id: "W15",
    label: "エクスプローラーを開く",
    keys: ["Win", "E"],
  },
  {
    id: "W16",
    label: "設定を開く",
    keys: ["Win", "I"],
  },
  {
    id: "W17",
    label: "タスクマネージャーを開く",
    keys: ["Ctrl", "Shift", "Esc"],
  },
  {
    id: "W03",
    label: "ウィンドウを最大化する",
    keys: ["Win", "↑"],
  },
  {
    id: "W04",
    label: "最大化解除・最小化",
    keys: ["Win", "↓"],
    hint: "同じウィンドウで必要に応じて繰り返す",
  },
  {
    id: "W06",
    label: "左右半分に配置する",
    keys: ["Win", "← / →"],
  },
  {
    id: "W07",
    label: "画面の四隅に配置する",
    keys: ["Win", "方向キー"],
    hint: "Winを押したまま ← / →、続けて ↑ / ↓",
  },
  {
    id: "W02",
    label: "別画面に移動する",
    keys: ["Win", "Shift", "← / →"],
  },
  {
    id: "W11",
    label: "ウィンドウを閉じる",
    keys: ["Alt", "F4"],
  },
] as const satisfies readonly {
  id: string;
  label: string;
  keys: readonly string[];
  hint?: string;
}[];

export type OperationId = (typeof operationRegistry)[number]["id"];

export function isOperationId(value: unknown): value is OperationId {
  return operationRegistry.some(({ id }) => id === value);
}

export function operationById(id: OperationId) {
  const operation = operationRegistry.find((operation) => operation.id === id);
  if (!operation) throw new Error("INVALID_OPERATION");
  return operation;
}
