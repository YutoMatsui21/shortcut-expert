import type { LearningRow } from "./learning.ts";
export type RecordsPeriod = 7 | 30;
export type RecordsFilter = "learning-mastered" | "learning" | "all";
export type RecordsSort = "rate" | "mouse" | "improvement" | "key" | "total";
export type RecordsQuery = {
  period: RecordsPeriod;
  filter: RecordsFilter;
  sort: RecordsSort;
};
export const defaultRecordsQuery: RecordsQuery = {
  period: 7,
  filter: "learning-mastered",
  sort: "rate",
};
const recordsFilters: readonly unknown[] = [
  "learning-mastered",
  "learning",
  "all",
] satisfies RecordsFilter[];
const recordsSorts: readonly unknown[] = [
  "rate",
  "mouse",
  "improvement",
  "key",
  "total",
] satisfies RecordsSort[];
const recordsQueryFields = new Set(["period", "filter", "sort"]);

function hasQueryFields(
  value: object,
): value is Record<keyof RecordsQuery, unknown> {
  const fields = Object.keys(value);
  return (
    fields.length === recordsQueryFields.size &&
    fields.every((field) => recordsQueryFields.has(field))
  );
}

export function isRecordsQuery(value: unknown): value is RecordsQuery {
  if (!value || typeof value !== "object") return false;
  if (!hasQueryFields(value)) return false;
  return (
    (value.period === 7 || value.period === 30) &&
    recordsFilters.includes(value.filter) &&
    recordsSorts.includes(value.sort)
  );
}
export type RecordMetrics = {
  mouse: number | null;
  key: number | null;
  total: number | null;
  rate: number | null;
  barRate: number | null;
};
export type RecordComparison = {
  mouse: number | null;
  key: number | null;
  total: number | null;
  improvement: number | null;
  hasMissingCoverage: boolean;
};
export type RecordsReadModel = {
  from: string;
  to: string;
  revision: number;
  query: RecordsQuery;
  priorFrom: string;
  priorTo: string;
  rows: (LearningRow & {
    barRate: number | null;
    previous: RecordMetrics;
    comparison: RecordComparison;
  })[];
  summary: RecordMetrics;
  appLaunches: number | null;
  previous: RecordMetrics;
  comparison: RecordComparison;
};
