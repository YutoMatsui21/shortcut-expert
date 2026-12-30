import type {
  Bounds,
  ObserverCandidate,
  WindowEvidenceResult,
} from "../../shared/coach.ts";

export const finalDiagnosticKeys = [
  "kind-window",
  "kind-placement",
  "kind-compound",
  "kind-close",
  "kind-switch",
  "kind-taskbar",
  "kind-snap",
  "kind-other",
  "origin-mouse",
  "origin-key",
  "origin-unknown",
  "injected",
  "conflicted",
  "route-max-button",
  "route-min-button",
  "route-caption-double-click",
  "route-caption-top-drag",
  "route-caption-drag",
  "route-win-up",
  "route-win-down",
  "route-mouse-state-fallback",
  "route-unknown",
  "route-other",
  "operation-maximize",
  "operation-restore",
  "operation-minimize",
  "operation-other",
  "before-normal",
  "before-maximized",
  "before-minimized",
  "before-other",
  "after-normal",
  "after-maximized",
  "after-minimized",
  "after-other",
  "before-arranged-true",
  "before-arranged-false",
  "before-arranged-unknown",
  "after-arranged-true",
  "after-arranged-false",
  "after-arranged-unknown",
  "input-recent",
  "input-old",
  "input-invalid",
  "target-unmatched",
  "moving",
  "elevated",
  "same-monitor",
  "different-monitor",
  "monitor-unknown",
  "app-category-known",
  "app-category-unknown",
] as const;
export type FinalDiagnosticKey = (typeof finalDiagnosticKeys)[number];
const lookup = (
  values: Record<string, FinalDiagnosticKey>,
  value: string,
  fallback: FinalDiagnosticKey,
): FinalDiagnosticKey =>
  Object.hasOwn(values, value) ? values[value] : fallback;

const kinds: Record<string, FinalDiagnosticKey> = {
  window: "kind-window",
  placement: "kind-placement",
  "compound-drag": "kind-compound",
  "caption-click": "kind-compound",
  "window-close": "kind-close",
  "window-switch": "kind-switch",
  "taskbar-input": "kind-taskbar",
  "snap-invocation": "kind-snap",
};
const routes: Record<string, FinalDiagnosticKey> = {
  "max-button": "route-max-button",
  "min-button": "route-min-button",
  "caption-double-click": "route-caption-double-click",
  "caption-top-drag": "route-caption-top-drag",
  "caption-drag": "route-caption-drag",
  "win-up": "route-win-up",
  "win-down": "route-win-down",
  "mouse-state-fallback": "route-mouse-state-fallback",
  unknown: "route-unknown",
};

// Bounded categories only; never retain raw evidence, routes, process names, geometry or input timing.
export function finalCandidateDiagnostics(
  value: ObserverCandidate,
): FinalDiagnosticKey[] {
  const keys: FinalDiagnosticKey[] = [];
  keys.push(
    lookup(kinds, value.evidence.kind, "kind-other"),
    value.origin === "mouse"
      ? "origin-mouse"
      : value.origin === "key"
        ? "origin-key"
        : "origin-unknown",
  );
  if (value.injected) keys.push("injected");
  if (value.conflicted) keys.push("conflicted");
  keys.push(lookup(routes, value.route, "route-other"));
  if (value.evidence.kind !== "window") return keys;
  keys.push(...windowDiagnostics(value.evidence.result));
  return keys;
}

function windowDiagnostics(e: WindowEvidenceResult): FinalDiagnosticKey[] {
  const keys: FinalDiagnosticKey[] = [];
  const ops: Record<string, FinalDiagnosticKey> = {
    maximize: "operation-maximize",
    restore: "operation-restore",
    minimize: "operation-minimize",
  };
  keys.push(lookup(ops, e.operation, "operation-other"));
  keys.push(...transitionDiagnostics(e));
  keys.push(inputAge(e.inputAgeMs));
  if (!e.targetMatched) keys.push("target-unmatched");
  if (e.moving) keys.push("moving");
  if (e.elevated) keys.push("elevated");
  keys.push(monitorDiagnostic(e.fromMonitor, e.toMonitor));
  keys.push(
    ["ordinary-window", "chrome", "obsidian", "code", "chatgpt"].includes(e.app)
      ? "app-category-known"
      : "app-category-unknown",
  );
  return keys;
}

function transitionDiagnostics(e: WindowEvidenceResult): FinalDiagnosticKey[] {
  return [
    lookup(beforeStates, e.before.state, "before-other"),
    lookup(afterStates, e.after.state, "after-other"),
    arrangedDiagnostic(e.before.arranged, "before"),
    arrangedDiagnostic(e.afterArranged, "after"),
  ];
}

const beforeStates = {
  normal: "before-normal",
  maximized: "before-maximized",
  minimized: "before-minimized",
} satisfies Record<string, FinalDiagnosticKey>;

const afterStates = {
  normal: "after-normal",
  maximized: "after-maximized",
  minimized: "after-minimized",
} satisfies Record<string, FinalDiagnosticKey>;

function arrangedDiagnostic(
  value: boolean | null | undefined,
  stage: "before" | "after",
): FinalDiagnosticKey {
  if (value === true)
    return stage === "before" ? "before-arranged-true" : "after-arranged-true";
  if (value === false)
    return stage === "before"
      ? "before-arranged-false"
      : "after-arranged-false";
  return stage === "before"
    ? "before-arranged-unknown"
    : "after-arranged-unknown";
}

function inputAge(ms: number): FinalDiagnosticKey {
  if (!Number.isFinite(ms) || ms < 0) return "input-invalid";
  return ms <= 1000 ? "input-recent" : "input-old";
}

function monitorDiagnostic(
  from?: Bounds | null,
  to?: Bounds | null,
): FinalDiagnosticKey {
  if (!from || !to) return "monitor-unknown";
  const same =
    from.x === to.x &&
    from.y === to.y &&
    from.width === to.width &&
    from.height === to.height;
  return same ? "same-monitor" : "different-monitor";
}
