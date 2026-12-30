import assert from "node:assert/strict";
import type { BrowserWindow } from "electron";
import { localDate } from "../../core/dates";
import { SqliteRepository } from "../../main/sqlite-repository";
import type { NotificationResult } from "../../main/standard-notification";
import { maximizeSample } from "../support/maximize";
import { selectPage, waitForLearning } from "../support/navigation";
import type { ValidationContext } from "../validation-runtime";

async function checkLearning(window: BrowserWindow) {
  await selectPage(window, "ショートカット一覧");
  await waitForLearning(
    window,
    `document.querySelector('[data-learning-operation="W03"] .key-rate')?.textContent.includes('50.0%')`,
  );
  assert.deepEqual(
    await window.webContents.executeJavaScript(
      `Array.from(document.querySelectorAll('.learning-group'), group=>group.querySelector('.learning-rows').children.length)`,
    ),
    [5, 7],
  );
  assert.equal(
    await window.webContents.executeJavaScript(
      `document.querySelector('[data-learning-operation="W12"] + [data-learning-operation="W18"]')?.textContent.includes('新しいウィンドウを開く')`,
    ),
    true,
  );
  await window.webContents.executeJavaScript(
    "window.coach.setLearningState('W03','mastered')",
  );
  await waitForLearning(
    window,
    `document.querySelector('[data-learning-operation="W03"] select').value === 'mastered' && !document.querySelector('[data-learning-operation="W03"] select').disabled`,
  );
}

async function checkMeasurement({
  window,
  coach,
}: Pick<ValidationContext, "window" | "coach">) {
  await window.webContents.executeJavaScript(
    "document.querySelector('.gear-button').click()",
  );
  const measurement = `document.querySelector('.settings-switch[aria-label="計測"]')`;
  await waitForLearning(
    window,
    `${measurement}?.getAttribute('aria-checked') === 'true' && !${measurement}.disabled`,
  );
  for (const enabled of [false, true]) {
    await window.webContents.executeJavaScript(`${measurement}.click()`);
    await waitForLearning(
      window,
      `${measurement}?.getAttribute('aria-checked') === '${enabled}' && !${measurement}.disabled`,
    );
    const state = coach.snapshot();
    assert.equal(state.error, null);
    assert.equal(state.observing, enabled);
  }
}

export async function runSmoke(
  { coach, observer, repository, window }: ValidationContext,
  notices: NotificationResult[],
) {
  assert.ok(repository instanceof SqliteRepository);
  assert.equal(coach.snapshot().observing, true);
  const today = localDate();
  const sample = maximizeSample(today);
  await observer.inject({ ...sample, origin: "mouse", route: "max-button" });
  await observer.inject({ ...sample, sequence: 2, transaction: 2 });
  await coach.idle();
  const records = await repository.query(today, today);
  assert.equal(records.counts[today].W03?.key, 1);
  assert.equal(records.counts[today].W03?.mouse, 1);
  assert.deepEqual(
    notices.map((n) => n.status),
    ["requested", "show-event", "api-returned"],
  );
  await checkLearning(window);
  await selectPage(window, "記録");
  await waitForLearning(
    window,
    `document.querySelector('[data-kpi="rate"]')?.textContent === '50.0%'`,
  );
  await checkMeasurement({ window, coach });
  return {
    fixtureOnly: true,
    renderer: true,
    sqliteWorker: true,
    standardToastRequests: 1,
    naturalInputVerified: false,
    osToastDisplayVerified: false,
  };
}
