import { operationById } from "./operation-registry.ts";

export const standardAppLaunches = {
  explorer: {
    ...operationById("W15"),
    keyRoute: "win-e",
  },
  settings: {
    ...operationById("W16"),
    keyRoute: "win-i",
  },
  "task-manager": {
    ...operationById("W17"),
    keyRoute: "ctrl-shift-esc",
  },
} as const;

export type StandardApp = keyof typeof standardAppLaunches;
export type StandardAppLaunch = (typeof standardAppLaunches)[StandardApp];
