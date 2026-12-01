import assert from "node:assert/strict";
import { mock, test } from "node:test";
import { localDate } from "../../../src/core/dates.ts";
import { SqliteRepository } from "../../../src/main/sqlite-repository.ts";
import type { RecordMutation } from "../../../src/shared/storage.ts";
import {
  startCoachRuntime,
  type Harness,
} from "../../support/coach-runtime.ts";
import {
  candidateFixture,
  deferred,
  v2Fixture,
} from "../../support/fixtures.ts";

void test("sleep during deletion retires the old helper and the tray can cancel a pending restart", async (t) => {
  const { harness } = await startCoachRuntime(t);
  await checkWakeDuringDeletion(harness);
  await checkTrayStopWhileDeleting(harness);
});

async function checkWakeDuringDeletion(harness: Harness) {
  const day = await seedRecord(harness);
  const generation = harness.generation;
  let exits = 0;
  harness.shutdown = async () => {
    exits++;
  };
  const finish = await holdReset(harness);
  try {
    harness.power.emit("suspend");
    assert.equal(harness.published?.resumingAfterSleep, true);
    harness.power.emit("resume");
  } finally {
    await finish();
  }
  assert.equal((await harness.api.getSnapshot()).observing, true);
  assert.equal(exits, 1);
  assert.equal(harness.generation, generation + 1);
  assert.deepEqual((await harness.api.getRecords(day, day)).counts, {});
}

async function checkTrayStopWhileDeleting(harness: Harness) {
  const day = await seedRecord(harness);
  const generation = harness.generation;
  harness.power.emit("suspend");
  const finish = await holdReset(harness);
  try {
    harness.power.emit("resume");
    const item = harness.trayMenu[2];
    assert.equal(item.label, "全停止");
    assert.equal(item.enabled, true);
    assert.ok(item.click);
    item.click(
      {} as Electron.MenuItem,
      {} as Electron.BrowserWindow,
      {} as Electron.KeyboardEvent,
    );
  } finally {
    await finish();
  }
  const stopped = await harness.api.getSnapshot();
  assert.equal(stopped.observing, false);
  assert.equal(stopped.settings.recordingEnabled, false);
  assert.equal(stopped.error, null);
  assert.equal(harness.generation, generation);
  assert.deepEqual((await harness.api.getRecords(day, day)).counts, {});
}

async function seedRecord(harness: Harness): Promise<string> {
  const day = localDate();
  harness.deliver(
    v2Fixture(candidateFixture({ date: day, generation: harness.generation })),
  );
  await harness.api.getSnapshot();
  const stored = await harness.api.getRecords(day, day);
  assert.equal(stored.counts[day]?.W03?.mouse, 1);
  return day;
}

async function holdReset(harness: Harness) {
  const entered = deferred<void>();
  const release = deferred<void>();
  const commit = mock.method(
    SqliteRepository.prototype,
    "commit",
    async function (this: SqliteRepository, value: RecordMutation) {
      entered.resolve();
      await release.promise;
      assert.equal(value.reset, true);
      await this.commit(value);
    },
    { times: 1 },
  );
  const deletion = harness.api.deleteCounts("fixture-confirmed");
  const resetPending = await Promise.race([
    entered.promise.then(() => true),
    deletion.then(() => false),
  ]);
  assert.equal(resetPending, true, "deletion must reach the held SQLite reset");
  return async () => {
    release.resolve();
    commit.mock.restore();
    await deletion;
    // Wait for earlier resume and stop commands in the Main control queue.
    await harness.api.getLearning();
  };
}
