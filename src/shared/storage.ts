import type { Counts, OperationId, Settings } from "./coach.ts";
import { standardAppLaunches } from "./standard-app-launch.ts";
export const recordOperations: OperationId[] = [
  "W12",
  "W01",
  ...Object.values(standardAppLaunches).map(({ id }) => id),
  "W18",
  "W03",
  "W04",
  "W06",
  "W07",
  "W02",
  "W11",
];

export type Coverage = {
  knowledge: "observed" | "not-observed" | "legacy-unknown";
  activeMs: number;
  gap: boolean;
  capabilityRevision: string;
};
export type CoverageDays = Record<
  string,
  Partial<Record<OperationId, Coverage>>
>;
export type RecordRange = {
  counts: Counts;
  coverage: CoverageDays;
  revision: number;
};
export type StorageState = RecordRange & {
  settings: Settings;
  epoch: number;
  highWater: string;
};
export type RecordMutation = {
  epoch: number;
  writeSession: string;
  sequence: number;
  today: string;
  count?: { day: string; operation: OperationId; origin: "mouse" | "key" };
  counts?: { day: string; operation: OperationId; origin: "mouse" | "key" }[];
  coverage: { day: string; operation: OperationId; value: Coverage }[];
  reset?: boolean;
};
export interface DurableRepository {
  load(today: string): Promise<StorageState>;
  commit(mutation: RecordMutation): Promise<void>;
  query(from: string, to: string): Promise<RecordRange>;
  saveSettings(settings: Settings): Promise<void>;
  reconnect(): Promise<void>;
  close(): Promise<void>;
}
export function daysBefore(day: string, amount: number): string {
  const date = new Date(day + "T00:00:00Z");
  date.setUTCDate(date.getUTCDate() - amount);
  return date.toISOString().slice(0, 10);
}
