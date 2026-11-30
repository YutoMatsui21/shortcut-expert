import type { Bounds } from "../shared/coach.ts";

export type ObjectValue = Record<string, unknown>;
export type Origin = "mouse" | "key";
export function object(value: unknown): value is ObjectValue {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
export function keys(value: ObjectValue, names: string): boolean {
  const expected = names.split(" ");
  return (
    Object.keys(value).length === expected.length &&
    expected.every((key) => Object.hasOwn(value, key))
  );
}
export function integer(value: unknown, max: number, min = 0): value is number {
  return (
    typeof value === "number" &&
    Number.isInteger(value) &&
    value >= min &&
    value <= max
  );
}
export function oneOf(value: unknown, options: string): boolean {
  return typeof value === "string" && options.split(" ").includes(value);
}
export function confirmed(value: ObjectValue, names: string): boolean {
  return names.split(" ").every((name) => value[name] === true);
}
function positiveFinite(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value) && value > 0;
}
export function bounds(value: unknown): value is Bounds {
  if (!object(value) || !keys(value, "x y width height")) return false;
  const coordinates = [value.x, value.y].every(
    (n) => typeof n === "number" && Number.isFinite(n),
  );
  return (
    coordinates && positiveFinite(value.width) && positiveFinite(value.height)
  );
}
export function nullableBounds(value: unknown): boolean {
  return value === null || bounds(value);
}
export function originRoute(
  route: unknown,
  origin: Origin,
  mouseRoutes: string,
  keyRoutes: string,
): boolean {
  return oneOf(route, origin === "mouse" ? mouseRoutes : keyRoutes);
}
