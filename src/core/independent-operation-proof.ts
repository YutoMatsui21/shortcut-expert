import type { Bounds, IndependentProof } from "../shared/coach.ts";
import { standardAppLaunches } from "../shared/standard-app-launch.ts";
import {
  bounds,
  confirmed,
  integer,
  keys,
  nullableBounds,
  object,
  oneOf,
  originRoute,
  type ObjectValue,
  type Origin,
} from "./independent-proof-fields.ts";
import { stateProof } from "./independent-state-proof.ts";

const switchLimits = {
  mouse: { input: 1500, settle: 1500, minimumSettle: 0 },
  key: { input: 15000, settle: 2000, minimumSettle: 250 },
};
function switchTiming(value: ObjectValue, origin: Origin): boolean {
  const { input, settle, minimumSettle } = switchLimits[origin];
  return (
    integer(value.inputAgeMs, input) &&
    integer(value.settleMs, settle, minimumSettle) &&
    value.settleMs <= value.inputAgeMs
  );
}
function switchProof(value: ObjectValue, origin: Origin): boolean {
  return (
    confirmed(value, "windowsDifferent eligible foregroundMatched") &&
    switchTiming(value, origin) &&
    nullableBounds(value.monitor)
  );
}
const monitorFields = ["x", "y", "width", "height"] as const;
function differentMonitors(from: Bounds, to: Bounds): boolean {
  return monitorFields.some((field) => from[field] !== to[field]);
}
function monitorMoveGeometry(value: ObjectValue): boolean {
  return (
    bounds(value.fromMonitor) &&
    bounds(value.toMonitor) &&
    differentMonitors(value.fromMonitor, value.toMonitor)
  );
}
function monitorMoveDirection(value: ObjectValue): boolean {
  return (
    (value.moveDirection === null ||
      oneOf(value.moveDirection, "left right")) &&
    typeof value.twoDisplayLayoutConfirmed === "boolean"
  );
}
function monitorMoveProof(value: ObjectValue): boolean {
  return (
    confirmed(value, "moveConfirmed layoutStable") &&
    integer(value.inputAgeMs, 1000) &&
    monitorMoveGeometry(value) &&
    monitorMoveDirection(value)
  );
}
function placementProof(value: ObjectValue, origin: Origin): boolean {
  return (
    oneOf(
      value.shape,
      "left-half right-half left-top right-top left-bottom right-bottom",
    ) &&
    confirmed(value, "placementConfirmed layoutStable") &&
    integer(value.inputAgeMs, origin === "mouse" ? 1000 : 15000) &&
    bounds(value.monitor)
  );
}
function closeProof(value: ObjectValue): boolean {
  return (
    (value.hidden === true || value.destroyed === true) &&
    integer(value.inputAgeMs, 15000) &&
    nullableBounds(value.monitor)
  );
}
function shellTaskbarRoute(value: ObjectValue): boolean {
  return oneOf(value.route, "start-click search-click taskbar-shift-click");
}
function taskbarProof(value: ObjectValue): boolean {
  const shell = shellTaskbarRoute(value);
  return (
    integer(value.slot, 10, 1) &&
    value.mappingConfirmed === true &&
    integer(value.snapshotAgeMs, 750) &&
    integer(value.confirmationAgeMs, shell ? 5000 : 2500) &&
    (!shell ||
      oneOf(value.result, "new-window existing-window additional-window")) &&
    nullableBounds(value.monitor)
  );
}
function launchProof(value: ObjectValue, origin: Origin): boolean {
  const app = value.app;
  if (
    (app !== "explorer" && app !== "settings" && app !== "task-manager") ||
    !oneOf(value.result, "new-window foreground-confirmed") ||
    !integer(value.inputAgeMs, 5000)
  )
    return false;
  if (origin === "key")
    return value.route === standardAppLaunches[app].keyRoute;
  if (value.route === "taskbar-click") return value.result === "new-window";
  if (value.route === "taskbar-context-click") return app === "task-manager";
  return true;
}
type OperationProofKind = Exclude<IndependentProof["kind"], "state">;
type OperationProofSchema = {
  fields: string | ((value: ObjectValue) => string);
  mouseRoutes: string;
  keyRoutes: string;
  verify(value: ObjectValue, origin: Origin): boolean;
};
const operationProofs = {
  switch: {
    fields:
      "kind route windowsDifferent eligible foregroundMatched inputAgeMs settleMs monitor",
    mouseRoutes: "direct-click",
    keyRoutes: "alt-tab",
    verify: switchProof,
  },
  "monitor-move": {
    fields:
      "kind route moveConfirmed layoutStable inputAgeMs fromMonitor toMonitor moveDirection twoDisplayLayoutConfirmed",
    mouseRoutes: "caption-drag",
    keyRoutes: "win-shift-left win-shift-right",
    verify: monitorMoveProof,
  },
  placement: {
    fields:
      "kind route shape placementConfirmed layoutStable inputAgeMs monitor",
    mouseRoutes: "caption-edge-drag",
    keyRoutes: "win-held-arrows",
    verify: placementProof,
  },
  close: {
    fields: (value: ObjectValue) =>
      Object.hasOwn(value, "hidden")
        ? "kind route hidden inputAgeMs monitor"
        : "kind route destroyed inputAgeMs monitor",
    mouseRoutes: "close-button accessibility-close-button",
    keyRoutes: "alt-f4",
    verify: closeProof,
  },
  taskbar: {
    fields: (value: ObjectValue) => {
      const base =
        "kind route slot mappingConfirmed snapshotAgeMs confirmationAgeMs monitor";
      return shellTaskbarRoute(value) ? base + " result" : base;
    },
    mouseRoutes: "taskbar-click taskbar-shift-click start-click search-click",
    keyRoutes: "win-digit win-shift-digit",
    verify: taskbarProof,
  },
  "standard-app-launch": {
    fields: "kind app route result inputAgeMs",
    mouseRoutes:
      "start-click search-click taskbar-click start-context-click taskbar-context-click desktop-shortcut",
    keyRoutes: "win-e win-i ctrl-shift-esc",
    verify: launchProof,
  },
} satisfies Record<OperationProofKind, OperationProofSchema>;

function isOperationProofKind(kind: unknown): kind is OperationProofKind {
  return typeof kind === "string" && Object.hasOwn(operationProofs, kind);
}

function operationProof(
  value: ObjectValue,
  origin: Origin,
  schema: OperationProofSchema,
): boolean {
  return (
    keys(
      value,
      typeof schema.fields === "string" ? schema.fields : schema.fields(value),
    ) &&
    originRoute(value.route, origin, schema.mouseRoutes, schema.keyRoutes) &&
    schema.verify(value, origin)
  );
}

export function proof(
  value: unknown,
  origin: Origin,
): value is IndependentProof {
  if (!object(value)) return false;
  const kind = value.kind;
  if (kind === "state") return stateProof(value, origin);
  return (
    isOperationProofKind(kind) &&
    operationProof(value, origin, operationProofs[kind])
  );
}
