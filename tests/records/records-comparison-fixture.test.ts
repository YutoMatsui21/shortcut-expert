import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { mock, test } from "node:test";
import { SqliteRepository } from "../../src/main/sqlite-repository.ts";
import { daysBefore, type RecordRange } from "../../src/shared/storage.ts";

class ComparisonWindow {
  show() {}
  focus() {}
  webContents = {
    async executeJavaScript(script: string) {
      if (script.includes("new Promise")) return true;
      if (script.includes('[data-kpi="rate"]'))
        return { rate: "75.0%", improvement: "+0.0pt" };
      assert.match(script, /nav button.*click/);
    },
  };
}

mock.module("electron", {
  namedExports: { app: {}, BrowserWindow: ComparisonWindow },
});
const { BrowserWindow } = await import("electron");
const { seedComparisonCoverage, runRecordsComparisonE2E } =
  await import("../../src/validation/e2e/records-comparison.ts");

const today = "2026-11-30";
const previousPeriod = "2026-11-23";
const firstDay = "2026-10-02";

test("comparison fixture stores both periods, known zero coverage and distinct gaps in SQLite", async (t) => {
  t.mock.timers.enable({ apis: ["Date"], now: new Date(2026, 10, 30, 12) });
  const root = await mkdtemp(join(tmpdir(), "coach-comparison-fixture-"));
  const repository = new SqliteRepository(
    root,
    resolve("src/main/storage-worker.ts"),
  );
  t.after(async () => {
    try {
      await repository.close();
    } finally {
      await rm(root, { recursive: true, force: true });
    }
  });
  await seedComparisonCoverage(repository);
  const range = await repository.query(firstDay, today);
  assert.deepEqual(range.counts, {
    [today]: { W03: { mouse: 1, key: 3 } },
    [previousPeriod]: { W03: { mouse: 3, key: 1 } },
  });
  assert.deepEqual(
    (await repository.query("2026-10-01", "2026-10-01")).coverage,
    {},
  );
  checkObservedDays(range);
  checkGaps(range);
  const { settings } = await repository.load(today);
  assert.equal(settings.opened, true);
  assert.equal(settings.states?.W03, "learning");
  assert.equal(settings.states?.W12, "mastered");
  assert.equal(settings.states?.W01, "excluded");
});

test("comparison Fixture E2E rejects an incorrect displayed comparison", async () => {
  const window = new BrowserWindow();
  await assert.rejects(runRecordsComparisonE2E(window), {
    name: "AssertionError",
    actual: "+0.0pt",
    expected: "+50.0pt",
  });
});

function checkObservedDays({ coverage }: RecordRange) {
  assert.deepEqual(Object.keys(coverage).sort()[0], firstDay);
  assert.equal(Object.keys(coverage).length, 60);
  for (let offset = 0; offset < 60; offset++) {
    const date = daysBefore(today, offset);
    const start = new Date(date + "T00:00:00");
    const end = new Date(daysBefore(date, -1) + "T00:00:00");
    const observed = {
      knowledge: "observed",
      gap: false,
      activeMs: end.getTime() - start.getTime(),
      capabilityRevision: "comparison-fixture",
    };
    assert.deepEqual(coverage[date].W03, observed);
    assert.deepEqual(coverage[date].W12, observed);
  }
}

function checkGaps({ coverage }: RecordRange) {
  const gap = {
    knowledge: "observed",
    activeMs: 1000,
    gap: true,
    capabilityRevision: "comparison-fixture",
  };
  assert.deepEqual(coverage[previousPeriod].W02, gap);
  assert.deepEqual(coverage[today].W04, gap);
  assert.equal(coverage[previousPeriod].W04, undefined);
  assert.equal(coverage[today].W02, undefined);
}
