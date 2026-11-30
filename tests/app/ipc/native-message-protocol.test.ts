import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { test, mock, type TestContext } from "node:test";
import { classify } from "../../../src/core/detector.ts";
import { DurableCoach } from "../../../src/core/durable-coach.ts";
import { SqliteRepository } from "../../../src/main/sqlite-repository.ts";
import type {
  CandidateV2,
  Evidence,
  ShortcutNotice,
} from "../../../src/shared/coach.ts";
import { candidateFixture, v2Fixture } from "../../support/fixtures.ts";
mock.module("electron", { namedExports: { app: {} } });
const { candidateV2 } = await import("../../../src/main/observer.ts");

test("v2はvariant必須項目を検証し、許可した証拠だけをCoreへ渡す", () => {
  const sample = v2Fixture();
  if (sample.evidence.kind !== "window") throw new Error("fixture");
  assert.deepEqual(candidateV2(sample), sample);
  assert.deepEqual(
    candidateV2({
      ...sample,
      title: "private",
      evidence: {
        ...sample.evidence,
        result: {
          ...sample.evidence.result,
          path: "private",
          before: { state: "normal", arranged: false, title: "private" },
        },
      },
    }),
    sample,
  );
  for (const extra of [
    { transaction: 0 },
    { transaction: 1.5 },
    { sequence: 2 ** 31 },
    { generation: 0 },
    { protocolVersion: 3 },
    { origin: [] },
    { injected: null },
    { route: "x".repeat(65) },
    { evidence: { kind: "unknown" } },
    { evidence: { kind: "window", profile: "future", result: {} } },
  ])
    assert.equal(candidateV2({ ...sample, ...extra }), null);
  assert.equal(sample.evidence.kind, "window");
  if (sample.evidence.kind !== "window") throw new Error("fixture");
  for (const field of [
    "app",
    "before",
    "after",
    "afterArranged",
    "monitor",
    "fromMonitor",
    "toMonitor",
    "moveDirection",
  ]) {
    const result: Record<string, unknown> = { ...sample.evidence.result };
    delete result[field];
    assert.equal(
      candidateV2({ ...sample, evidence: { ...sample.evidence, result } }),
      null,
      field,
    );
  }
});

test("window証拠をenvelopeの余分な同名fieldで成功へ差し替えられない", () => {
  const sample = v2Fixture();
  if (sample.evidence.kind !== "window") throw new Error("fixture");
  const parsed = candidateV2({
    ...sample,
    targetMatched: true,
    evidence: {
      ...sample.evidence,
      result: { ...sample.evidence.result, targetMatched: false },
    },
  });
  assert.ok(parsed);
  assert.equal(classify(parsed), null);
});

const reserved: Evidence[] = [
  {
    kind: "shell-display",
    profile: "unverified",
    feature: "task-view",
    wasVisible: null,
    visible: null,
    targetMatched: null,
  },
  {
    kind: "activation",
    profile: "unverified",
    slot: null,
    appMatched: null,
    targetMatched: null,
    individualEquivalent: null,
    result: "unknown",
  },
  {
    kind: "global",
    profile: "unverified",
    feature: "desktop",
    targetsKnown: null,
    resultConfirmed: null,
  },
];
test("未実証profile・未知能力をfalse successへ変換しない", () => {
  for (const evidence of reserved) {
    const value = { ...v2Fixture(), evidence };
    assert.deepEqual(candidateV2(value), value);
    assert.equal(classify(value), null);
    const claimed = Object.fromEntries(
      Object.entries(evidence).map(([key, field]) => [
        key,
        field === null && key !== "slot" ? true : field,
      ]),
    );
    const unverified = candidateV2({ ...value, evidence: claimed });
    assert.ok(unverified);
    assert.equal(
      classify(unverified),
      null,
      "unverified profiles cannot claim success",
    );
    for (const field of Object.keys(evidence)) {
      const missing: Record<string, unknown> = { ...evidence };
      delete missing[field];
      assert.equal(
        candidateV2({ ...value, evidence: missing }),
        null,
        `${evidence.kind}.${field}`,
      );
    }
    assert.equal(
      candidateV2({
        ...value,
        evidence: { ...evidence, profile: "legacy-window-v1" },
      }),
      null,
    );
  }
  const value = v2Fixture();
  value.evidence.profile = "unverified";
  assert.equal(classify(value), null);
});

test("v2でも既存5操作の条件と同等キーを緩めない", () => {
  for (const origin of ["mouse", "key"] as const)
    for (const [index, legacy] of legacyWindowCases(origin).entries()) {
      const value = v2Fixture(legacy);
      checkLegacyWindowIdentity(value, origin, index);
      checkLegacyWindowRejections(value);
    }
  const arranged = v2Fixture(
    candidateFixture({ before: { state: "normal", arranged: true } }),
  );
  assert.equal(classify(arranged)?.shortcut, "Win + ↑");
});

function legacyWindowCases(origin: "mouse" | "key") {
  const fromMonitor = { x: -1920, y: 0, width: 1920, height: 1080 };
  const toMonitor = { ...fromMonitor, x: 0 };
  return [
    candidateFixture({
      origin,
      route: origin === "mouse" ? "max-button" : "win-up",
    }),
    candidateFixture({
      origin,
      operation: "minimize",
      after: { state: "minimized" },
      route: origin === "mouse" ? "min-button" : "win-down",
    }),
    candidateFixture({
      origin,
      operation: "restore",
      before: { state: "maximized", arranged: false },
      after: { state: "normal" },
      afterArranged: false,
      route: origin === "mouse" ? "max-button" : "win-down",
    }),
    candidateFixture({
      origin,
      operation: "close",
      after: { state: "closed" },
      route: origin === "mouse" ? "close-button" : "alt-f4",
    }),
    candidateFixture({
      origin,
      operation: "monitor-move",
      moveConfirmed: true,
      afterArranged: false,
      after: { state: "normal" },
      fromMonitor,
      toMonitor,
      moveDirection: "right",
      route: origin === "mouse" ? "caption-drag" : "win-shift-right",
    }),
  ];
}

function checkLegacyWindowIdentity(
  value: CandidateV2,
  origin: "mouse" | "key",
  index: number,
) {
  const observation = classify(value)!;
  assert.equal(
    observation.operation,
    ["W03", "W04", "W04", "W11", "W02"][index],
  );
  assert.equal(observation.origin, origin);
  assert.equal(
    observation.shortcut,
    ["Win + ↑", "Win + ↓", "Win + ↓", "Alt + F4", "Win + Shift + →"][index],
  );
}

function checkLegacyWindowRejections(value: CandidateV2) {
  for (const invalid of [
    { injected: true },
    { conflicted: true },
    { origin: "unknown" as const },
    { route: "unverified-route" },
  ])
    assert.equal(classify({ ...value, ...invalid }), null);
  assert.equal(value.evidence.kind, "window");
  if (value.evidence.kind !== "window") return;
  for (const invalid of [
    { inputAgeMs: 1001 },
    { targetMatched: false },
    { elevated: true },
    { moving: true },
  ]) {
    assert.equal(
      classify({
        ...value,
        evidence: {
          ...value.evidence,
          result: { ...value.evidence.result, ...invalid },
        },
      }),
      null,
    );
  }
}

async function durableFixture(
  t: TestContext,
  notify: (notice: ShortcutNotice) => Promise<boolean>,
) {
  const directory = await mkdtemp(join(tmpdir(), "coach-protocol-v2-"));
  const repository = new SqliteRepository(
    directory,
    resolve("src/main/storage-worker.ts"),
  );
  t.after(async () => {
    await repository.close();
    await rm(directory, { recursive: true, force: true });
  });
  const coach = new DurableCoach({
    repository,
    session: repository.session,
    date: () => "2026-10-11",
    now: () => 0,
    capabilities: () => [],
    notify,
    changed: () => {},
  });
  await coach.initialize();
  assert.equal(coach.snapshot().error, null);
  coach.begin(1);
  return coach;
}

test("Coreは完了順を採用し、transaction/sequenceの再配送・差替え・旧世代・protocol混在を拒否する", async (t) => {
  const notices: ShortcutNotice[] = [];
  const coach = await durableFixture(t, async (notice) => {
    notices.push(notice);
    return true;
  });
  const event = (sequence: number, transaction: number): CandidateV2 =>
    v2Fixture(candidateFixture({ sequence }), transaction);
  await coach.accept(event(1, 2));
  await coach.accept(event(2, 1)); // late completion of an earlier input
  await coach.accept(event(3, 2)); // same input, new sequence
  await coach.accept(event(3, 3)); // same sequence, replacement content
  await coach.accept({ ...event(4, 4), generation: 2 });
  await coach.accept({
    ...event(5, 5),
    protocolVersion: 1,
  } as unknown as CandidateV2);
  await coach.accept({ ...event(6, 6), evidence: reserved[0] });
  await coach.accept(event(7, 6)); // excluded transaction cannot become success
  assert.equal(coach.snapshot().counts["2026-10-11"].W03?.mouse, 2);
  assert.equal(notices.length, 2);
  await coach.accept(event(8, 5000));
  await coach.accept(event(9, 1)); // retired tombstone
  coach.stop();
  await coach.accept(event(10, 10));
  coach.begin(2);
  await coach.accept({ ...event(1, 1), generation: 2 });
  assert.equal(coach.snapshot().counts["2026-10-11"].W03?.mouse, 4);
  coach.stop();
  coach.begin(3);
  await coach.accept({
    ...event(1, 1),
    generation: 3,
    protocolVersion: 1,
  } as unknown as CandidateV2);
  await coach.accept({ ...event(2, 2), generation: 3 });
  assert.equal(coach.snapshot().counts["2026-10-11"].W03?.mouse, 5);
});

test("直列化待ちの候補を呼出し元から差し替えられない", async (t) => {
  const coach = await durableFixture(t, async () => false);
  const value = v2Fixture();
  const accepting = coach.accept(value);
  value.origin = "key";
  await accepting;
  assert.deepEqual(coach.snapshot().counts["2026-10-11"].W03, {
    mouse: 1,
    key: 0,
  });
});
