import {
  integer,
  keys,
  nullableBounds,
  oneOf,
  originRoute,
  type ObjectValue,
  type Origin,
} from "./independent-proof-fields.ts";

function nullableBoolean(value: unknown): boolean {
  return value === null || typeof value === "boolean";
}
function stateFields(value: ObjectValue): boolean {
  return (
    keys(
      value,
      "kind route action before after beforeArranged afterArranged inputAgeMs monitor",
    ) &&
    oneOf(value.before, "normal maximized") &&
    nullableBoolean(value.beforeArranged) &&
    nullableBoolean(value.afterArranged) &&
    integer(value.inputAgeMs, stateInputLimit(value.route)) &&
    nullableBounds(value.monitor)
  );
}
function maximizeState(value: ObjectValue, origin: Origin): boolean {
  const inputValid = originRoute(
    value.route,
    origin,
    "max-button caption-double-click caption-top-drag mouse-state-fallback inactive-max-button inactive-state-fallback",
    "win-up",
  );
  return (
    value.before === "normal" &&
    value.after === "maximized" &&
    inputValid &&
    knownMaximizeStart(value, origin)
  );
}
function stateInputLimit(route: unknown): number {
  return oneOf(
    route,
    "mouse-state-fallback inactive-max-button inactive-min-button inactive-state-fallback",
  )
    ? 500
    : 1000;
}
function knownMaximizeStart(value: ObjectValue, origin: Origin): boolean {
  return (
    origin !== "mouse" ||
    value.beforeArranged !== null ||
    oneOf(value.route, "inactive-max-button inactive-state-fallback")
  );
}
function restoreState(value: ObjectValue, origin: Origin): boolean {
  return (
    value.before === "maximized" &&
    value.after === "normal" &&
    value.afterArranged === false &&
    originRoute(
      value.route,
      origin,
      "max-button caption-double-click mouse-state-fallback",
      "win-down",
    )
  );
}
function minimizeState(value: ObjectValue, origin: Origin): boolean {
  const startValid = origin !== "key" || value.beforeArranged === false;
  return (
    value.after === "minimized" &&
    startValid &&
    originRoute(
      value.route,
      origin,
      "min-button mouse-state-fallback inactive-min-button inactive-state-fallback",
      "win-down",
    )
  );
}
export function stateProof(value: ObjectValue, origin: Origin): boolean {
  if (!stateFields(value)) return false;
  switch (value.action) {
    case "maximize":
      return maximizeState(value, origin);
    case "restore":
      return restoreState(value, origin);
    case "minimize":
      return minimizeState(value, origin);
    default:
      return false;
  }
}
