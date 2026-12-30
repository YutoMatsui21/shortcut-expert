import { screen } from "electron";
import type { CandidateV2, Evidence } from "../../shared/coach";
export type WindowSample = CandidateV2 & {
  evidence: Extract<Evidence, { kind: "window" }>;
};
export function maximizeSample(today: string): WindowSample {
  return {
    type: "candidate",
    protocolVersion: 2,
    generation: 1,
    sequence: 1,
    transaction: 1,
    date: today,
    origin: "key",
    route: "win-up",
    injected: false,
    conflicted: false,
    evidence: {
      kind: "window",
      profile: "legacy-window-v1",
      result: {
        app: "chrome",
        operation: "maximize",
        before: { state: "normal", arranged: false },
        after: { state: "maximized" },
        moving: false,
        elevated: false,
        targetMatched: true,
        inputAgeMs: 100,
        monitor: screen.getPrimaryDisplay().bounds,
        afterArranged: null,
        fromMonitor: null,
        toMonitor: null,
        moveDirection: null,
      },
    },
  };
}
