import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { test, mock } from "node:test";
import { classifyProof } from "../../src/core/detection/independent-proofs.ts";
import { classify } from "../../src/core/detector.ts";
import { DurableCoach } from "../../src/core/durable-coach.ts";
import { proof } from "../../src/core/independent-operation-proof.ts";
import { SqliteRepository } from "../../src/main/sqlite-repository.ts";
import {
  independentTaskbarFixture,
  taskbarFixture,
} from "../support/fixtures.ts";
mock.module("electron", { namedExports: { app: {} } });
const { candidateV2 } = await import("../../src/main/observer.ts");

test("shell launches require a confirmed eligible outcome and the pre-click taskbar slot", () => {
  for (const route of ["start-click", "search-click", "taskbar-shift-click"]) {
    for (const [result, operation, shortcut] of [
      ["new-window", "W12", "Win + 0"],
      ["existing-window", "W12", "Win + 0"],
      ["additional-window", "W18", "Win + Shift + 0"],
    ] as const) {
      const facts = {
        kind: "taskbar",
        route,
        result,
        slot: 10,
        mappingConfirmed: true,
        snapshotAgeMs: 750,
        confirmationAgeMs: 5000,
        monitor: null,
      };
      assert.ok(proof(facts, "mouse"));
      assert.deepEqual(classifyProof(facts, "mouse"), {
        operation,
        shortcut,
        monitor: null,
      });
      assert.equal(proof(facts, "key"), false);
      for (const invalid of [
        { result: undefined },
        { result: "unknown-window" },
        { slot: 11 },
        { mappingConfirmed: false },
        { snapshotAgeMs: 751 },
        { confirmationAgeMs: 5001 },
        { appId: "fixture" },
      ])
        assert.equal(proof({ ...facts, ...invalid }, "mouse"), false);
    }
  }
});

test("W12 schema, numbers, strict meaning and unknown/negative evidence", () => {
  for (const origin of ["mouse", "key"] as const)
    for (let slot = 1; slot <= 10; slot++) {
      const fixture = taskbarFixture(origin, 1, slot);
      assert.deepEqual(candidateV2(fixture), fixture);
      assert.equal(classify(fixture)?.operation, "W12");
      assert.equal(
        classify(fixture)?.shortcut,
        `Win + ${slot === 10 ? 0 : slot}`,
      );
      checkNegativeEvidence(fixture);
      checkStrictSchema(fixture);
    }
});

function checkNegativeEvidence(fixture: ReturnType<typeof taskbarFixture>) {
  for (const extra of [
    { injected: true },
    { conflicted: true },
    { origin: "unknown" as const },
    { route: "alt-tab" },
    { date: "invalid" },
  ])
    assert.equal(classify({ ...fixture, ...extra }), null);
  for (const extra of [
    { slot: null },
    { slot: 0 },
    { slot: 11 },
    { slot: 1.5 },
    { mappingConfirmed: false },
    { snapshotAgeMs: 751 },
    { snapshotAgeMs: -1 },
    { snapshotAgeMs: NaN },
    { confirmationAgeMs: 2501 },
    { confirmationAgeMs: -1 },
  ])
    assert.equal(
      classify({ ...fixture, evidence: { ...fixture.evidence, ...extra } }),
      null,
    );
}

function checkStrictSchema(fixture: ReturnType<typeof taskbarFixture>) {
  for (const field of [
    "profile",
    "slot",
    "mappingConfirmed",
    "snapshotAgeMs",
    "confirmationAgeMs",
    "monitor",
  ]) {
    const evidence: Record<string, unknown> = { ...fixture.evidence };
    delete evidence[field];
    assert.equal(candidateV2({ ...fixture, evidence }), null, field);
  }
  for (const extra of [
    { profile: "unverified" },
    { slot: 11 },
    { slot: "1" },
    { mappingConfirmed: "true" },
    { snapshotAgeMs: Infinity },
    { monitor: {} },
  ])
    assert.equal(
      candidateV2({
        ...fixture,
        evidence: { ...fixture.evidence, ...extra },
      }),
      null,
    );
  assert.deepEqual(
    candidateV2({
      ...fixture,
      appId: "private",
      evidence: { ...fixture.evidence, appId: "private" },
    }),
    fixture,
  );
}

test("W12 real SQLite: both origins, three states, save-before-notify, replay, pause/stop and failure recovery", async (t) => {
  const root = await mkdtemp(join(tmpdir(), "taskbar-input-"));
  const repository = new SqliteRepository(
    root,
    resolve("src/main/storage-worker.ts"),
  );
  t.after(async () => {
    await repository.close();
    await rm(root, { force: true, recursive: true });
  });
  const notices: string[] = [];
  const coach = new DurableCoach({
    repository,
    session: repository.session,
    date: () => "2026-10-21",
    now: () => 0,
    capabilities: () => [],
    changed: () => {},
    notify: async (value) => {
      assert.ok(
        (await repository.query("2026-10-21", "2026-10-21")).counts[
          "2026-10-21"
        ].W12?.mouse,
      );
      notices.push(value.shortcut);
      return true;
    },
  });
  await coach.initialize();
  coach.begin(1);
  let seq = await deliverTaskbarStates(coach);
  assert.deepEqual(notices, ["Win + 0"]);
  assert.deepEqual(coach.snapshot().counts["2026-10-21"].W12, {
    mouse: 3,
    key: 3,
  });
  assert.equal(coach.snapshot().counts["2026-10-21"].W01, undefined);
  await coach.setLearningState("W12", "learning");
  coach.pauseNotifications(true);
  await coach.accept(taskbarFixture("mouse", ++seq));
  coach.stop();
  await coach.accept(taskbarFixture("mouse", ++seq));
  coach.begin(2);
  coach.pauseNotifications(false);
  await checkWriteRecovery(coach, repository, () => notices.length);
  coach.begin(3);
  await coach.accept({ ...taskbarFixture("key", 1), generation: 3 });
  const records = await repository.query("2026-10-21", "2026-10-21");
  assert.deepEqual(records.counts["2026-10-21"].W12, { mouse: 5, key: 4 });
  const learning = await coach.getLearning("2026-10-21");
  assert.ok(JSON.stringify(learning).includes("W12"));
  await verifyAdditionalWindowStates(coach, notices);
  assert.equal(
    coach.snapshot().coverage?.["2026-10-21"].W12?.knowledge,
    "not-observed",
  );
});

async function verifyAdditionalWindowStates(
  coach: DurableCoach,
  notices: string[],
) {
  let sequence = 1;
  for (const state of ["learning", "mastered", "excluded"] as const) {
    await coach.setLearningState("W18", state);
    for (const origin of ["mouse", "key"] as const) {
      await coach.accept(additionalFixture(origin, ++sequence));
    }
  }
  assert.deepEqual(coach.snapshot().counts["2026-10-21"].W18, {
    mouse: 3,
    key: 3,
  });
  assert.deepEqual(coach.snapshot().counts["2026-10-21"].W12, {
    mouse: 5,
    key: 4,
  });
  assert.deepEqual(notices, ["Win + 0", "Win + Shift + 3"]);
}

async function checkWriteRecovery(
  coach: DurableCoach,
  repository: SqliteRepository,
  notifications: () => number,
) {
  const commit = repository.commit.bind(repository);
  let fail = true;
  repository.commit = async (value) => {
    const writesCounts = value.count || value.counts?.length;
    if (fail && writesCounts) throw new Error("fixture-write-failure");
    return commit(value);
  };
  await coach.accept({ ...taskbarFixture("mouse", 1), generation: 2 });
  assert.equal(coach.snapshot().pendingSave, true);
  assert.equal(notifications(), 1);
  fail = false;
  await coach.retrySave();
  assert.equal(coach.snapshot().pendingSave, false);
  assert.equal(notifications(), 1, "retry does not resurrect notification");
}

async function deliverTaskbarStates(coach: DurableCoach) {
  let seq = 0;
  for (const state of ["learning", "mastered", "excluded"] as const) {
    await coach.setLearningState("W12", state);
    for (const origin of ["mouse", "key"] as const) {
      const fixture = taskbarFixture(origin, ++seq);
      await coach.accept(fixture);
      await coach.accept(fixture);
      await coach.accept({ ...fixture, sequence: ++seq }); // a new delivery for same transaction
    }
  }
  return seq;
}

function additionalFixture(origin: "mouse" | "key", seq: number) {
  const event = independentTaskbarFixture(origin, seq, 3);
  assert.equal(event.evidence.kind, "independent-results");
  const [result] = event.evidence.results;
  assert.equal(result.kind, "taskbar");
  result.route = origin === "mouse" ? "taskbar-shift-click" : "win-shift-digit";
  if (origin === "mouse") result.result = "additional-window";
  return { ...event, generation: 3 };
}
