import assert from "node:assert/strict";
import test from "node:test";
import { shellPassed } from "../../scripts/acceptance/windows-e2e-product.mjs";

void test("a standard Search click requires exactly one native launch proof", () => {
  const searchRoute = "search-settings-click";
  const observed = {
    evidence: {
      results: [{ kind: "standard-app-launch", route: "search-click" }],
    },
  };
  for (const [candidates, expected] of [
    [[observed], true],
    [[], false],
    [[observed, observed], false],
  ] as const) {
    assert.equal(
      shellPassed(searchRoute, {
        code: 0,
        interrupted: false,
        releaseUnconfirmed: false,
        foregroundRestored: true,
        shellRestored: true,
        systemTool: { opened: true, closed: true },
        launch: { via: searchRoute, candidates },
      }),
      expected,
    );
  }
});

void test("the new shell click cases require the route used by the native proof", () => {
  const base = {
    code: 0,
    interrupted: false,
    releaseUnconfirmed: false,
    foregroundRestored: true,
    shellRestored: true,
    systemTool: { opened: true, closed: true },
  };
  for (const [via, expected] of [
    ["start-all-settings-click", "start-click"],
    ["start-pinned-explorer-click", "start-click"],
    ["search-recent-task-manager-click", "search-click"],
    ["search-top-settings-click", "search-click"],
  ] as const) {
    for (const route of ["start-click", "search-click"]) {
      const candidates = [
        { evidence: { results: [{ kind: "standard-app-launch", route }] } },
      ];
      assert.equal(
        shellPassed(via, { ...base, launch: { via, candidates } }),
        route === expected,
      );
    }
  }
});

void test("a shell W12 fixture requires the expected outcome, slot and restoration", () => {
  const via = "search-taskbar-existing-click";
  const base = {
    code: 0,
    interrupted: false,
    releaseUnconfirmed: false,
    foregroundRestored: true,
    shellRestored: true,
    taskbar: { pinned: true, restored: true },
  };
  const activation = {
    kind: "taskbar",
    route: "search-click",
    slot: 10,
    result: "existing-window",
  };
  const launch = (outcome = activation) => ({
    via,
    slot: 10,
    existing: true,
    activated: true,
    candidates: [{ evidence: { results: [outcome] } }],
  });
  assert.equal(shellPassed(via, { ...base, launch: launch() }), true);
  const extra = "search-taskbar-additional-click";
  for (const result of ["additional-window", "new-window", "existing-window"]) {
    assert.equal(
      shellPassed(extra, {
        ...base,
        launch: {
          ...launch({ ...activation, result }),
          via: extra,
          existing: false,
        },
      }),
      result === "additional-window",
    );
  }
  assert.equal(
    shellPassed(via, {
      ...base,
      launch: launch({ ...activation, result: "new-window" }),
    }),
    false,
  );
  assert.equal(
    shellPassed(via, { ...base, launch: launch({ ...activation, slot: 9 }) }),
    false,
  );
  assert.equal(
    shellPassed(via, {
      ...base,
      taskbar: { ...base.taskbar, restored: false },
      launch: launch(),
    }),
    false,
  );
});

void test("Start pinned validation requires the temporary Start pin to be removed", () => {
  const base = {
    code: 0,
    interrupted: false,
    releaseUnconfirmed: false,
    foregroundRestored: true,
    shellRestored: true,
    taskbar: { pinned: true, restored: true },
  };
  for (const via of [
    "os-start-pinned-taskbar-cold-click",
    "start-pinned-taskbar-cold-click",
  ]) {
    for (const startPinRestored of [false, true]) {
      const launch = {
        via,
        activated: true,
        existing: false,
        slot: 8,
        startPinRestored,
        candidates: via.startsWith("os-")
          ? []
          : [
              {
                evidence: {
                  results: [
                    {
                      kind: "taskbar",
                      route: "start-click",
                      slot: 8,
                      result: "new-window",
                    },
                  ],
                },
              },
            ],
      };
      assert.equal(shellPassed(via, { ...base, launch }), startPinRestored);
    }
  }
});
