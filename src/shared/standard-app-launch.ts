export const standardAppLaunches = {
  explorer: {
    id: "W15",
    label: "エクスプローラーを開く",
    keys: ["Win", "E"],
    keyRoute: "win-e",
  },
  settings: {
    id: "W16",
    label: "設定を開く",
    keys: ["Win", "I"],
    keyRoute: "win-i",
  },
  "task-manager": {
    id: "W17",
    label: "タスクマネージャーを開く",
    keys: ["Ctrl", "Shift", "Esc"],
    keyRoute: "ctrl-shift-esc",
  },
} as const;

export type StandardApp = keyof typeof standardAppLaunches;
export type StandardAppLaunch = (typeof standardAppLaunches)[StandardApp];
