import assert from "node:assert/strict";
import { learningGroups } from "../../renderer/src/shortcut-display.ts";

type OperationLabel = [string, string];

export function checkOperationLabels(
  page: "ショートカット一覧" | "記録",
  rows: OperationLabel[],
): void {
  const expected = learningGroups.flatMap(({ operations }) =>
    operations.map(({ id, label }): OperationLabel => [id, label]),
  );
  assert.equal(rows.length, expected.length, page);
  if (page === "記録") {
    // Records can be sorted independently, but each ID must occur exactly once.
    assert.deepEqual(new Map(rows), new Map(expected), page);
    return;
  }
  assert.deepEqual(rows, expected, page);
}
