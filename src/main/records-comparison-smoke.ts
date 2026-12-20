import assert from "node:assert/strict";
import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import { app, type BrowserWindow } from "electron";
import { localDate } from "../core/dates.ts";
import { learningOperations } from "../shared/learning.ts";
import { daysBefore, type RecordMutation } from "../shared/storage.ts";
import { selectPage, waitForLearning } from "./learning-smoke.ts";
import type { SqliteRepository } from "./sqlite-repository.ts";

// Called only by --storage-smoke --comparison-smoke, before the fixture Coach is created.
export async function seedComparisonCoverage(repository: SqliteRepository) {
  const today = localDate();
  const state = await repository.load(today);
  const commit = comparisonCommit(repository, today, state.epoch);
  await seedComparisonCounts(today, commit);
  for (let offset = 0; offset < 60; offset++) {
    await commit({ coverage: comparisonCoverage(today, offset) });
  }
  await repository.saveSettings({
    opened: true,
    muted: [],
    states: Object.fromEntries(
      learningOperations.map((op) => [
        op.id,
        op.id === "W03"
          ? "learning"
          : op.id === "W12"
            ? "mastered"
            : "excluded",
      ]),
    ),
  });
}

function comparisonCommit(
  repository: SqliteRepository,
  today: string,
  epoch: RecordMutation["epoch"],
) {
  let sequence = 0;
  return (fields: Pick<RecordMutation, "coverage" | "count">) =>
    repository.commit({
      epoch,
      writeSession: repository.session,
      sequence: ++sequence,
      today,
      ...fields,
    });
}

async function seedComparisonCounts(
  today: string,
  commit: ReturnType<typeof comparisonCommit>,
) {
  // Complete coverage must be born observed; migration's unknown/gap is deliberately irreversible.
  for (const [offset, origin, times] of [
    [0, "mouse", 1],
    [0, "key", 3],
    [7, "mouse", 3],
    [7, "key", 1],
  ] as const) {
    for (let i = 0; i < times; i++) {
      await commit({
        coverage: [],
        count: { day: daysBefore(today, offset), operation: "W03", origin },
      });
    }
  }
}

function comparisonCoverage(
  today: string,
  offset: number,
): RecordMutation["coverage"] {
  const day = daysBefore(today, offset),
    next = daysBefore(day, -1);
  const activeMs =
    new Date(next + "T00:00:00").getTime() -
    new Date(day + "T00:00:00").getTime();
  const coverage: RecordMutation["coverage"] = (["W03", "W12"] as const).map(
    (operation) => ({
      day,
      operation,
      value: {
        knowledge: "observed",
        activeMs,
        gap: false,
        capabilityRevision: "comparison-fixture",
      },
    }),
  );
  const incomplete = comparisonGap(day, offset);
  if (incomplete) coverage.push(incomplete);
  return coverage;
}

function comparisonGap(
  day: string,
  offset: number,
): RecordMutation["coverage"][number] | undefined {
  const operation = offset === 7 ? "W02" : offset === 0 ? "W04" : undefined;
  if (!operation) return undefined;
  return {
    day,
    operation,
    value: {
      knowledge: "observed",
      activeMs: 1000,
      gap: true,
      capabilityRevision: "comparison-fixture",
    },
  };
}

export async function runRecordsComparisonSmoke(window: BrowserWindow) {
  window.show();
  window.focus();
  await selectPage(window, "記録");
  const page = comparisonPage(window);
  await page.ready();
  await checkComparisonRows(window, page);
  await checkComparisonIpc(window);
  const sizes: unknown[] = [];
  await checkComparisonFilters(window, page);
  const decisions = await checkComparisonDecisions(window, page);
  await writeFile(
    join(app.getPath("userData"), "records-comparison-decisions.json"),
    JSON.stringify({ fixtureOnly: true, decisions }, null, 2),
  );
  await writeFile(
    join(app.getPath("userData"), "records-comparison-layout.json"),
    JSON.stringify({ fixtureOnly: true, sizes }, null, 2),
  );
  return {
    fixtureOnly: true,
    comparisonDecisionTable: true,
    sqliteWorker: true,
    realIpc: true,
    filters: true,
    naturalInputVerified: false,
  };
}

function comparisonPage(window: BrowserWindow) {
  const ready = () =>
    waitForLearning(
      window,
      `document.querySelector('.records-scroll')?.getAttribute('aria-busy') === 'false'`,
    );
  const choose = async (label: string, value: string) => {
    await window.webContents.executeJavaScript(`(() => {
      const select = document.querySelector('.records-page select[aria-label=${JSON.stringify(label)}]');
      Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(select, ${JSON.stringify(value)});
      select.dispatchEvent(new Event('change', {bubbles:true}));
    })()`);
    await ready();
  };
  const read = () =>
    window.webContents.executeJavaScript(`(() => {
    const text = selector => document.querySelector(selector)?.textContent;
    return {rate:text('[data-kpi="rate"]'),key:text('[data-kpi="key"]'),mouse:text('[data-kpi="mouse"]'),
      improvement:text('.record-usage [data-comparison]'),keyDifference:text('[data-kpi="key"] + .count-comparison [data-comparison]'),
      mouseDifference:text('[data-kpi="mouse"] + .count-comparison [data-comparison]'), appLaunches:text('[data-kpi="app-launches"]'),
      info:document.querySelectorAll('.records-page .coverage-info').length,
      rows:[...document.querySelectorAll('.record-table tbody tr')].map(row => ({id:row.dataset.operation,
        improvement:row.querySelector('[data-comparison]').textContent, missing:!!row.querySelector('.coverage-info'),
        mouse:row.querySelector('[data-kind="mouse"]').textContent,key:row.querySelector('[data-kind="key"]').textContent,
        rate:row.querySelector('.record-rate').textContent}))};
  })()`);
  return { ready, choose, read };
}

type ComparisonPage = ReturnType<typeof comparisonPage>;

async function checkComparisonRows(
  window: BrowserWindow,
  { choose, read }: ComparisonPage,
) {
  let view = await read();
  assert.equal(view.rate, "75.0%");
  assert.equal(view.improvement, "+50.0pt");
  assert.equal(view.info, 0);
  await choose("集計対象", "all");
  view = await read();
  assert.equal(view.key, "8回");
  assert.equal(view.mouse, "3回");
  assert.equal(view.improvement, "+50.5pt");
  assert.equal(view.keyDifference, "+6");
  assert.equal(view.mouseDifference, "-4");
  assert.equal(view.appLaunches, "ー");
  const row = (id: string) =>
    view.rows.find((r: { id: string }) => r.id === id)!;
  assert.equal(row("W03").improvement, "+50.0pt");
  assert.equal(row("W03").missing, false);
  assert.equal(row("W11").improvement, "+25.0pt");
  assert.equal(row("W11").missing, false); // legacy positive counts
  assert.equal(row("W02").improvement, "ー");
  assert.equal(row("W02").key, "2"); // prior known zero
  assert.equal(row("W04").improvement, "ー");
  assert.equal(row("W04").key, "0");
  assert.ok(row("W04").rate.includes("記録なし"));
  assert.equal(row("W06").improvement, "ー");
  assert.equal(row("W06").key, "0");
  assert.ok(row("W06").rate.includes("0.0%"));
  assert.equal(row("W07").improvement, "ー");
  assert.equal(row("W07").key, "ー");
  assert.equal(row("W12").improvement, "ー");
  assert.equal(row("W12").missing, false);
  assert.equal(view.info, 0); // Missing coverage remains in the model, without warning UI.
  assert.equal(
    await window.webContents.executeJavaScript(
      `document.querySelector('.record-table-heading [aria-label="キー率の計算方法"]')?.querySelector('img').classList.contains('imgHelpIconHover')`,
    ),
    true,
  );
}

async function checkComparisonIpc(window: BrowserWindow) {
  // Count differences for observed zero / unknown must also arrive intact over the real IPC.
  const model = await window.webContents.executeJavaScript(
    `window.coach.getRecordSummary({period:7,filter:'all',sort:'rate'})`,
  );
  assert.equal(
    model.rows.find((r: { id: string }) => r.id === "W02").comparison.key,
    2,
  );
  assert.equal(
    model.rows.find((r: { id: string }) => r.id === "W04").comparison.mouse,
    -2,
  );
  assert.equal(
    model.rows.find((r: { id: string }) => r.id === "W06").comparison.total,
    null,
  );
  assert.equal(
    model.rows.find((r: { id: string }) => r.id === "W07").comparison.total,
    null,
  );
}

async function checkComparisonFilters(
  window: BrowserWindow,
  { ready, choose, read }: ComparisonPage,
) {
  assert.equal(
    await window.webContents.executeJavaScript(
      `document.querySelector('[aria-label="前期間比について"] .tooltip')?.textContent`,
    ),
    "直前の7日間との差です。",
  );
  await choose("集計対象", "learning");
  let view = await read();
  assert.equal(view.info, 0);
  assert.equal(view.improvement, "+50.0pt");
  assert.equal(
    await window.webContents.executeJavaScript(
      `!!document.querySelector('.coverage-tooltip')`,
    ),
    false,
  );
  await choose("期間", "30");
  view = await read();
  assert.equal(view.keyDifference, "+4");
  assert.equal(view.mouseDifference, "+4");
  assert.equal(view.improvement, "ー");
  assert.equal(view.info, 0);
  await choose("期間", "7");
  await window.webContents.executeJavaScript(
    `window.coach.setLearningState('W03','excluded')`,
  );
  await ready();
  view = await read();
  assert.equal(view.rate, "ー");
  assert.equal(view.key, "ー");
  assert.equal(view.info, 0);
  assert.equal(view.rows.length, 0);
  await choose("集計対象", "learning-mastered");
  view = await read();
  assert.equal(view.rate, "記録なし");
  assert.equal(view.key, "0回");
  assert.equal(view.keyDifference, "0");
  assert.equal(view.improvement, "ー");
  assert.equal(view.info, 0);
}

const comparisonDecisions = [
  [
    "W02",
    {
      rate: "100.0%",
      key: "2回",
      mouse: "0回",
      keyDifference: "+2",
      mouseDifference: "0",
      improvement: "ー",
    },
  ],
  [
    "W04",
    {
      rate: "記録なし",
      key: "0回",
      mouse: "0回",
      keyDifference: "0",
      mouseDifference: "-2",
      improvement: "ー",
    },
  ],
  [
    "W06",
    {
      rate: "0.0%",
      key: "0回",
      mouse: "1回",
      keyDifference: "ー",
      mouseDifference: "ー",
      improvement: "ー",
    },
  ],
  [
    "W07",
    {
      rate: "ー",
      key: "ー",
      mouse: "ー",
      keyDifference: "ー",
      mouseDifference: "ー",
      improvement: "ー",
    },
  ],
  [
    "W11",
    {
      rate: "75.0%",
      key: "3回",
      mouse: "1回",
      keyDifference: "+2",
      mouseDifference: "0",
      improvement: "+25.0pt",
    },
  ],
] as const;

async function checkComparisonDecisions(
  window: BrowserWindow,
  { ready, choose, read }: ComparisonPage,
) {
  // Isolate each decision-table row as a KPI as well, so count differences are visibly asserted.
  const decisions = [];
  for (const [id, expected] of comparisonDecisions) {
    await window.webContents.executeJavaScript(
      `window.coach.setLearningState('${id}','learning')`,
    );
    await choose("集計対象", "learning");
    const view = await read();
    for (const [key, value] of Object.entries(expected))
      assert.equal(view[key], value, id + " " + key);
    assert.equal(view.info, 0); // No missing-coverage UI.
    decisions.push({ id, ...view });
    await window.webContents.executeJavaScript(
      `window.coach.setLearningState('${id}','excluded')`,
    );
    await ready();
  }
  return decisions;
}
