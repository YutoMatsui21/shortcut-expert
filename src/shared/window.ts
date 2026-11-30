import type { Bounds } from "./coach.ts";

function isBoundsObject(value: unknown): value is object {
  return !!value && typeof value === "object" && !Array.isArray(value);
}

function isBoundsEntry([key, value]: [string, unknown]): boolean {
  return (
    ["x", "y", "width", "height"].includes(key) &&
    typeof value === "number" &&
    Number.isSafeInteger(value) &&
    Math.abs(value) <= 1_000_000
  );
}

function hasMinimumSize(value: object): boolean {
  return (
    "width" in value &&
    typeof value.width === "number" &&
    value.width >= 800 &&
    "height" in value &&
    typeof value.height === "number" &&
    value.height >= 600
  );
}

export function isNormalBounds(value: unknown): value is Bounds {
  if (!isBoundsObject(value)) return false;
  const fields = Object.entries(value);
  return (
    fields.length === 4 && fields.every(isBoundsEntry) && hasMinimumSize(value)
  );
}
