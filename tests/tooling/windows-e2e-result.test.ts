import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import test from "node:test";
import { readPersistedCounts } from "../../scripts/acceptance/windows-e2e-product.mjs";
import {
  compareTrial,
  fixtureTaskbarSlot,
  persistedCountsMatch,
  selectWindowsE2ECases,
} from "../../scripts/acceptance/windows-e2e-result.mjs";
import {
  matchesWindowDiagnosticKeys,
  windowDiagnosticKeys,
} from "../../src/shared/window-diagnostics.ts";

void test("Windows E2E requires the packaged app to support the helper's diagnostic keys", () => {
  assert.equal(matchesWindowDiagnosticKeys(windowDiagnosticKeys), true);
  assert.equal(
    matchesWindowDiagnosticKeys(windowDiagnosticKeys.slice(1)),
    false,
  );
  assert.equal(
    matchesWindowDiagnosticKeys([...windowDiagnosticKeys, "FutureCounter"]),
    false,
  );
  assert.equal(matchesWindowDiagnosticKeys(undefined), false);
});

void test("individual Windows E2E reruns can select any registered case", () => {
  assert.deepEqual(selectWindowsE2ECases("move-unaligned"), ["move-unaligned"]);
  assert.deepEqual(selectWindowsE2ECases("maximize,switch-twice,maximize"), [
    "maximize",
    "switch-twice",
    "maximize",
  ]);
  assert.equal(selectWindowsE2ECases("maximize,unknown"), null);
  assert.equal(selectWindowsE2ECases(""), null);
});

void test("taskbar input requires a unique visible fixture slot in a fully ordered taskbar", () => {
  const item = (id: string, x: number) => ({
    automationId: `Appid:${id}`,
    className: "Taskbar.TaskListButtonAutomationPeer",
    isOffscreen: false,
    isEnabled: true,
    x,
    width: 30,
  });
  const first = item("other", 0);
  const fixture = item("fixture", 50);
  assert.equal(
    fixtureTaskbarSlot([{ children: [fixture, first] }], "fixture"),
    2,
  );
  assert.equal(
    fixtureTaskbarSlot([fixture, { hasMoreChildren: true }], "fixture"),
    0,
  );
  assert.equal(
    fixtureTaskbarSlot([fixture, item("fixture", 100)], "fixture"),
    0,
  );
  assert.equal(
    fixtureTaskbarSlot([fixture, { ...first, x: 40 }], "fixture"),
    0,
  );
  assert.equal(
    fixtureTaskbarSlot(
      [fixture, { automationId: "Overflow", isOffscreen: false }],
      "fixture",
    ),
    0,
  );
  assert.equal(fixtureTaskbarSlot([first], "fixture"), 0);
  assert.equal(fixtureTaskbarSlot([fixture], "fixture", true), 0);
  assert.deepEqual(
    fixtureTaskbarSlot(
      [first, { ...fixture, y: 100, height: 20 }],
      "fixture",
      true,
    ),
    { slot: 2, x: 65, y: 110 },
  );
});

void test("compound and canceled trials require their own Windows and product evidence", () => {
  const compound = {
    ...maximize,
    events: { ...maximize.events, recipientLocations: 1 },
  };
  const result = {
    ...detected,
    caseId: "I152-WinForms-normal-maximize",
    classified: { W01: 1, W03: 1 },
  };
  assert.equal(compareTrial("background-max", compound, result, false), null);
  assert.equal(
    compareTrial(
      "background-max",
      compound,
      { ...result, classified: { W03: 1 } },
      false,
    ),
    "detection-mismatch",
  );
  assert.equal(
    persistedCountsMatch(
      [
        { operation: "W01", mouse: 1, key: 0 },
        { operation: "W03", mouse: 1, key: 0 },
      ],
      false,
      ["background-max"],
    ),
    true,
  );
  const canceled = { ...excluded, caseId: "N02-return" };
  assert.equal(
    compareTrial("drag-return", maximize, canceled, false),
    "os-evidence-mismatch",
  );
  const moved = {
    ...maximize,
    events: {
      ...maximize.events,
      dragEndpointReached: true,
      crossedMonitor: true,
    },
  };
  assert.equal(compareTrial("drag-return", moved, canceled, false), null);
});

const maximize = {
  os: { matched: true },
  events: { mouseCount: 2, keyCount: 0, locations: 1, closes: 0 },
};
const detected = {
  valid: true,
  caseId: "P03m",
  counts: { "2026-12-03": { W03: { mouse: 1, key: 0 } } },
  recordsPassed: true,
  notificationRequests: 1,
  notificationRequestPassed: true,
  candidates: 1,
  classified: { W03: 1 },
};
const excluded = {
  ...detected,
  counts: {},
  recordsPassed: false,
  notificationRequests: 0,
  notificationRequestPassed: false,
  candidates: 0,
  classified: {},
};

void test("automated windows E2E checks the OS outcome, detection and production exclusion", () => {
  assert.equal(compareTrial("maximize", maximize, detected, false), null);
  assert.equal(compareTrial("maximize", maximize, excluded, true), null);
  assert.equal(
    compareTrial(
      "maximize",
      { ...maximize, events: { ...maximize.events, mouseCount: 0 } },
      detected,
      false,
    ),
    "os-evidence-mismatch",
  );
  assert.equal(
    compareTrial("maximize", maximize, detected, true),
    "unexpected-detection",
  );
  assert.equal(
    compareTrial("maximize", maximize, { ...detected, candidates: 2 }, false),
    "detection-mismatch",
  );
  assert.equal(
    compareTrial("maximize", maximize, { ...detected, valid: false }, false),
    "invalid-product-trial",
  );
  assert.equal(
    compareTrial(
      "maximize",
      { ...maximize, events: { ...maximize.events, locations: 0 } },
      detected,
      false,
    ),
    "os-evidence-mismatch",
  );
});

void test("automated windows E2E checks all operation totals in the isolated database", () => {
  const rows = [
    { operation: "W03", mouse: 1, key: 0 },
    { operation: "W11", mouse: 0, key: 1 },
  ];
  assert.equal(persistedCountsMatch(rows, false), true);
  assert.equal(
    persistedCountsMatch(
      [...rows, { operation: "W12", mouse: 1, key: 0 }],
      false,
    ),
    false,
  );
  assert.equal(persistedCountsMatch(rows, true), false);
  assert.equal(persistedCountsMatch([], true), true);
  const snap = { operation: "W06", mouse: 0, key: 2 };
  const actions = ["maximize", "close", "snap-left", "snap-right", "right"];
  assert.equal(persistedCountsMatch([...rows, snap], false, actions), true);
  assert.equal(
    persistedCountsMatch([...rows, { ...snap, key: 1 }], false, actions),
    false,
  );
});

void test("automated windows E2E sums durable counts from the isolated records-v1 database", () => {
  const data = mkdtempSync(join(tmpdir(), "windows-e2e-reader-"));
  try {
    const records = join(data, "records-v1");
    mkdirSync(records);
    const db = new DatabaseSync(join(records, "records.sqlite"));
    try {
      db.exec(
        "CREATE TABLE counts (day TEXT, operation TEXT, mouse INTEGER, key INTEGER);" +
          "INSERT INTO counts VALUES ('2026-12-03','W03',1,0),('2026-12-04','W03',1,1);",
      );
    } finally {
      db.close();
    }
    const totals = readPersistedCounts(data);
    assert.equal(totals.length, 1);
    assert.equal(totals[0].operation, "W03");
    assert.equal(totals[0].mouse, 2);
    assert.equal(totals[0].key, 1);
  } finally {
    rmSync(data, { recursive: true, force: true });
  }
});
