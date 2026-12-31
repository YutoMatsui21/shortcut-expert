import assert from "node:assert/strict";
import { test } from "node:test";
import { classify as classifyV2 } from "../../src/core/detector.ts";
import { learningReadModel } from "../../src/core/learning.ts";
import { recordsReadModel } from "../../src/core/records.ts";
import { learningGroups } from "../../src/renderer/src/shortcut-display.ts";
import { learningOperations } from "../../src/shared/learning.ts";
import { operationRegistry } from "../../src/shared/operation-registry.ts";
import { defaultRecordsQuery } from "../../src/shared/records.ts";
import { recordOperations } from "../../src/shared/storage.ts";
import { snapFixture, v2Fixture } from "../support/fixtures.ts";
import type { Candidate } from "../support/fixtures.ts";

const classify = (value: Parameters<typeof v2Fixture>[0]) =>
  classifyV2(v2Fixture(value));

const ids = [
  "W12",
  "W18",
  "W01",
  "W15",
  "W16",
  "W17",
  "W03",
  "W04",
  "W06",
  "W07",
  "W02",
  "W11",
];
test("学習・記録の登録順と全カテゴリの操作が現行12操作を過不足なく含む", () => {
  assert.deepEqual(
    operationRegistry.map((op) => op.id),
    ids,
  );
  assert.deepEqual(recordOperations, ids);
  const displayed = learningGroups.flatMap((group) =>
    group.operations.map((op) => op.id),
  );
  assert.deepEqual(displayed.sort(), [...ids].sort());
});

test("現行操作を表示・集計する", () => {
  assert.deepEqual(
    learningOperations.map((v) => v.id),
    ids,
  );
  const records = {
    counts: {
      "2026-10-27": {
        W04: { mouse: 1, key: 2 },
      },
    },
    coverage: {},
    revision: 1,
  };
  const settings = { muted: [], opened: true };
  const learning = learningReadModel(records, settings, "2026-10-27");
  assert.deepEqual(
    learning.rows.map((v) => v.id),
    ids,
  );
  assert.equal(learning.rows.find((v) => v.id === "W04")?.total, 3);
  const summary = recordsReadModel(
    records,
    settings,
    "2026-10-27",
    defaultRecordsQuery,
  );
  assert.equal(summary.summary.total, 3);
});

test("W08は過去の有効な証拠でも初回版では採用しない", () => {
  for (const origin of ["mouse", "key"] as const)
    assert.equal(classify(snapFixture(origin)), null);
});

const minimize: Candidate = {
  type: "candidate",
  protocolVersion: 1,
  generation: 1,
  sequence: 1,
  app: "chrome",
  date: "2026-10-27",
  operation: "minimize",
  before: { state: "maximized", arranged: false },
  after: { state: "minimized" },
  origin: "mouse",
  route: "min-button",
  injected: false,
  conflicted: false,
  moving: false,
  elevated: false,
  targetMatched: true,
  inputAgeMs: 100,
  monitor: null,
};
test("最大化解除と最大化中の最小化ボタンはW04へ帰属し、代表キーを案内する", () => {
  const minimized = classify(minimize);
  assert.equal(minimized?.operation, "W04");
  assert.equal(minimized?.shortcut, "Win + ↓");
  const restored = classify({
    ...minimize,
    operation: "restore",
    after: { state: "normal" },
    afterArranged: false,
    route: "max-button",
  });
  assert.equal(restored?.operation, "W04");
  assert.equal(restored?.shortcut, "Win + ↓");
});
