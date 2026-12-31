import { validDate } from "../core/dates.ts";
import type { Counts, Settings } from "../shared/coach.ts";
import { isOperationId } from "../shared/operation-registry.ts";

function object(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
function keys(value: Record<string, unknown>, allowed: string[]): boolean {
  return Object.keys(value).every((key) => allowed.includes(key));
}
function validCounter(value: unknown): value is { mouse: number; key: number } {
  if (!object(value) || !keys(value, ["mouse", "key"])) return false;
  return ["mouse", "key"].every((kind) => {
    const count = value[kind];
    return (
      typeof count === "number" && Number.isSafeInteger(count) && count >= 0
    );
  });
}
function validDay(value: unknown): value is Counts[string] {
  return (
    object(value) &&
    Object.entries(value).every(
      ([operation, counter]) =>
        isOperationId(operation) && validCounter(counter),
    )
  );
}
function validCounts(value: unknown): value is Counts {
  return (
    object(value) &&
    Object.entries(value).every(
      ([date, day]) => validDate(date) && validDay(day),
    )
  );
}
function isVersionOneDocument(
  value: unknown,
  fields: string[],
): value is Record<string, unknown> {
  return (
    object(value) &&
    keys(value, ["schemaVersion", ...fields]) &&
    value.schemaVersion === 1
  );
}

export function countsDocument(value: unknown): Counts | null {
  if (!isVersionOneDocument(value, ["days"])) return null;
  return validCounts(value.days) ? value.days : null;
}
export function settingsDocument(value: unknown): Settings | null {
  if (!isVersionOneDocument(value, ["muted", "opened"])) return null;
  return typeof value.opened === "boolean" && validMuted(value.muted)
    ? { muted: value.muted, opened: value.opened }
    : null;
}

function validMuted(value: unknown): value is Settings["muted"] {
  return (
    Array.isArray(value) &&
    value.every(isOperationId) &&
    new Set(value).size === value.length
  );
}
