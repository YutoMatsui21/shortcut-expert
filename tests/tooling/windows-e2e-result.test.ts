import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import test from "node:test";
import {
  checkReadiness,
  stageHelper,
} from "../../scripts/acceptance/windows-e2e-build.mjs";
import {
  readPersistedCounts,
  shellPassed,
} from "../../scripts/acceptance/windows-e2e-product.mjs";
import {
  cases,
  compareTrial,
  persistedCountsMatch,
  productTrials,
  regressionBatches,
  selectWindowsE2ECases,
} from "../../scripts/acceptance/windows-e2e-result.mjs";
import { fixtureTaskbarSlot } from "../../scripts/acceptance/windows-e2e-taskbar.mjs";
import {
  automationInputCases,
  finalInputCases,
} from "../../src/main/final-input-cases.ts";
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

void test("each Windows route uses the acceptance definition, with explicit exclusions", () => {
  const definitions = [...finalInputCases, ...automationInputCases];
  for (const [name, route] of Object.entries(cases)) {
    const expected = definitions.find((item) => item.id === route.caseId);
    assert.ok(expected, name);
    assert.equal(route.definition, expected, name);
  }
  const ids = new Set(Object.values(cases).map((route) => route.caseId));
  assert.deepEqual(
    definitions
      .filter((c) => !ids.has(c.id))
      .map((c) => c.id)
      .sort(),
    ["ChatGPT", "Obsidian"]
      .flatMap((app) =>
        ["normal-maximize", "normal-minimize", "maximized-minimize"].map(
          (state) => `I152-${app}-${state}`,
        ),
      )
      .sort(),
  );
});

void test("cancelling a same-screen drag requires reaching the edge without crossing screens", () => {
  const negative = {
    ...excluded,
    caseId: "N67-cancel",
    nativeDiagnostics: hookProof(2, 2),
  };
  const events = {
    mouseCount: 2,
    keyCount: 2,
    locations: 2,
    dragEndpointReached: true,
    crossedMonitor: false,
  };
  const measurement = { os: { matched: true }, events };
  assert.equal(compareTrial("snap-cancel", measurement, negative, false), null);
  for (const missing of [
    { dragEndpointReached: false },
    { crossedMonitor: true },
    { keyCount: 0 },
  ]) {
    assert.equal(
      compareTrial(
        "snap-cancel",
        { ...measurement, events: { ...events, ...missing } },
        negative,
        false,
      ),
      "os-evidence-mismatch",
    );
  }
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
  const empty = (items: unknown[]) =>
    fixtureTaskbarSlot(items, "fixture", false, true);
  assert.equal(empty([]), 0);
  assert.equal(empty([first, fixture]), 10);
  assert.equal(empty([first, { hasMoreChildren: true }]), 0);
  assert.equal(
    empty([first, { automationId: "Overflow", isOffscreen: false }]),
    0,
  );
  assert.equal(
    empty(Array.from({ length: 10 }, (_, i) => item("test" + i, 50 * i))),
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

function hookProof(keys: number, buttons: number, normal = false) {
  return {
    InjectedKeyObserved: keys,
    InjectedButtonObserved: buttons,
    E2EKeyProcessed: normal ? 0 : keys,
    E2EMouseProcessed: normal ? 0 : buttons,
  };
}

const maximize = {
  os: { matched: true },
  events: { mouseCount: 2, keyCount: 0, locations: 1, closes: 0 },
};
const detected = {
  nativeDiagnostics: hookProof(0, 2),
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

void test("returning to the source requires forward Tab presses and a completed same-window decision", () => {
  const events = {
    mouseCount: 0,
    keyCount: 8,
    tabCount: 3,
    switcher: "XamlExplorerHostIslandWindow",
  };
  const actual = { os: { matched: true }, events };
  const proof = {
    ...hookProof(8, 0),
    W01Started: 1,
    W01TabDown: 3,
    W01Released: 1,
    W01Completed: 0,
    W01FinalSame: 1,
  };
  const trial = { ...excluded, caseId: "N01-return", nativeDiagnostics: proof };
  assert.equal(compareTrial("switch-return", actual, trial, false), null);
  for (const drift of [
    { W01Started: 0 },
    { W01TabDown: 1 },
    { W01Released: 0 },
    { W01Completed: 1 },
    { W01FinalSame: 0 },
  ])
    assert.equal(
      compareTrial(
        "switch-return",
        actual,
        { ...trial, nativeDiagnostics: { ...proof, ...drift } },
        false,
      ),
      "switch-proof-mismatch",
    );
  for (const drift of [
    { tabCount: 1 },
    { keyCount: 6 },
    { tabCount: 4 },
    { switcher: "ForegroundStaging" },
  ])
    assert.equal(
      compareTrial(
        "switch-return",
        { ...actual, events: { ...events, ...drift } },
        trial,
        false,
      ),
      "os-evidence-mismatch",
    );
  const normal = {
    ...trial,
    nativeDiagnostics: hookProof(8, 0, true),
  };
  assert.equal(compareTrial("switch-return", actual, normal, true), null);
  const four = { ...actual, events: { ...events, tabCount: 4, keyCount: 10 } };
  assert.equal(
    compareTrial("switch-return", four, normal, true),
    "helper-input-mismatch",
  );
  assert.equal(
    compareTrial(
      "switch-return",
      four,
      { ...normal, nativeDiagnostics: hookProof(10, 0, true) },
      true,
    ),
    null,
  );
});

void test("every Shell follow-up must reach the test detector, including releases", () => {
  for (const [action, caseId, count] of [
    ["task-view", "N10", 6],
    ["snap-layout", "N08", 6],
    ["select-layout", "N-layout", 8],
  ] as const) {
    const measurement = {
      os: { matched: true },
      events: { mouseCount: 0, keyCount: count, locations: 1 },
    };
    function result(received: number | null, normal = false) {
      const nativeDiagnostics =
        received === null
          ? null
          : { ...hookProof(count, 0), E2EKeyProcessed: received };
      return compareTrial(
        action,
        measurement,
        { ...excluded, caseId, nativeDiagnostics },
        normal,
      );
    }
    for (const received of [null, 0, 4, count - 1, count + 1])
      assert.equal(result(received), "helper-input-mismatch");
    assert.equal(result(count), null);
    assert.equal(result(0, true), null);
    assert.equal(result(count, true), "helper-input-mismatch");
  }
});

void test("browser negatives require the actual tab transition inside the same browser", () => {
  const original = {
    matched: true,
    beforeCount: 2,
    afterCount: 2,
    selectionChanged: false,
  };
  const switched = { ...original, selectionChanged: true };
  const closed = { ...original, afterCount: 1 };
  for (const [name, caseId, accepted] of [
    ["chrome-tab", "N01-tab", switched],
    ["chrome-tab-close", "N11-tab", closed],
  ] as const) {
    const trial = { ...excluded, caseId };
    assert.equal(
      compareTrial(name, { ...maximize, os: accepted }, trial, false),
      null,
    );
    for (const os of [
      original,
      { ...accepted, matched: false },
      { ...accepted, beforeCount: 1 },
    ]) {
      assert.equal(
        compareTrial(name, { ...maximize, os }, trial, false),
        "os-evidence-mismatch",
      );
    }
    assert.equal(
      compareTrial(
        name,
        { ...maximize, os: accepted },
        { ...trial, candidates: 1 },
        false,
      ),
      "unexpected-detection",
    );
  }
});

void test("launching through a menu requires the right route, a new window, and full cleanup", () => {
  const result = {
    code: 0,
    interrupted: false,
    releaseUnconfirmed: false,
    foregroundRestored: true,
    shellRestored: true,
    fixtureStopped: true,
    shortcutRemoved: true,
    catalogRemoved: true,
    launch: {
      via: "start",
      newProcess: true,
      visible: true,
      foreground: false,
    },
  };
  assert.equal(shellPassed("start", result), true);
  assert.equal(shellPassed("search", result), false);
  assert.equal(shellPassed("search-click", result), false);
  assert.equal(
    shellPassed("search-click", {
      ...result,
      launch: { ...result.launch, via: "search-click" },
    }),
    true,
  );
  const readOnly = {
    ...result,
    launch: { via: "search-settings-read", shellItem: true, helperItem: true },
  };
  assert.equal(shellPassed("search-settings-read", readOnly), true);
  assert.equal(shellPassed("search-click", readOnly), false);
  assert.equal(
    shellPassed("search-settings-read", {
      ...readOnly,
      launch: { ...readOnly.launch, helperItem: false },
    }),
    false,
  );
  for (const flag of ["newProcess", "visible"]) {
    assert.equal(
      shellPassed("start", {
        ...result,
        launch: { ...result.launch, [flag]: false },
      }),
      false,
    );
  }
  for (const flag of [
    "foregroundRestored",
    "shellRestored",
    "fixtureStopped",
    "shortcutRemoved",
    "catalogRemoved",
  ]) {
    assert.equal(shellPassed("start", { ...result, [flag]: false }), false);
  }
  const systemTool = { route: "settings", opened: true, closed: true };
  assert.equal(shellPassed("settings", { ...result, systemTool }), true);
  assert.equal(shellPassed("explorer", { ...result, systemTool }), false);
  assert.equal(
    shellPassed("settings", {
      ...result,
      systemTool: { ...systemTool, closed: false },
    }),
    false,
  );
  const taskbar = {
    attempted: true,
    stopped: true,
    pinned: true,
    unpinned: true,
    restored: true,
  };
  assert.equal(shellPassed("taskbar-cold", { ...result, taskbar }), true);
  for (const key of Object.keys(taskbar)) {
    assert.equal(
      shellPassed("taskbar-cold", {
        ...result,
        taskbar: { ...taskbar, [key]: false },
      }),
      false,
    );
  }
});

void test("a cold taskbar launch needs evidence that switching alone cannot supply", () => {
  const product = { ...detected, caseId: "P12m", classified: { W12: 1 } };
  const events = { ...maximize.events, switches: 1 };
  assert.equal(
    compareTrial("taskbar-cold", { ...maximize, events }, product, false),
    "os-evidence-mismatch",
  );
  const launched = { ...maximize, events: { ...events, launched: true } };
  assert.equal(compareTrial("taskbar-cold", launched, product, false), null);
  assert.equal(
    compareTrial("taskbar-cold", launched, product, true),
    "unexpected-detection",
  );
});

void test("automated windows E2E checks the OS outcome, detection and production exclusion", () => {
  assert.equal(compareTrial("maximize", maximize, detected, false), null);
  assert.equal(
    compareTrial(
      "maximize",
      maximize,
      {
        ...excluded,
        nativeDiagnostics: hookProof(0, 2, true),
      },
      true,
    ),
    null,
  );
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

const restoredDesktop = {
  code: 0,
  interrupted: false,
  releaseUnconfirmed: false,
  foregroundRestored: true,
  shellRestored: true,
};

void test("shell recovery must dismiss the verified surface and restore its source", () => {
  const proof = restoredDesktop;
  for (const outcome of [
    "start-restored",
    "start-absent",
    "start-ownership-unconfirmed",
    null,
  ]) {
    const guard = {
      route: "guard-start",
      neutral: true,
      stopped: true,
      startRecovery: outcome,
      startActivation: "esc-released",
    };
    assert.equal(
      shellPassed("guard-start", {
        ...proof,
        guard: { ...guard, startActivation: "esc-blocked" },
      }),
      false,
    );
    assert.equal(
      shellPassed("guard-start", { ...proof, guard }),
      outcome === "start-restored",
    );
  }
  for (const switchCancelled of [true, false]) {
    const guard = {
      route: "guard-switch",
      neutral: true,
      stopped: true,
      switchCancelled,
    };
    assert.equal(
      shellPassed("guard-switch", { ...proof, guard }),
      switchCancelled,
    );
  }
});

void test("real guard probes require the matching rejection or release, clean exit and neutral input", () => {
  const proof = restoredDesktop;
  for (const route of [
    "guard-focus",
    "guard-recipient",
    "guard-release",
    "guard-key",
    "guard-idle",
  ]) {
    const release = ["guard-release", "guard-key", "guard-idle"].includes(
      route,
    );
    const guard = {
      route,
      stopped: true,
      neutral: true,
      rejected: !release || route === "guard-idle",
      downs: +release,
      ups: +release,
      downVerified: release,
    };
    assert.equal(shellPassed(route, { ...proof, guard }), true);
    for (const drift of [
      { route: "other" },
      { stopped: false },
      { neutral: false },
      { downs: +!release },
      ...(route === "guard-idle" ? [{ rejected: false }] : []),
      ...(release
        ? [{ ups: 0 }, { downVerified: false }]
        : [{ rejected: false }, { ups: 1 }]),
    ]) {
      assert.equal(
        shellPassed(route, { ...proof, guard: { ...guard, ...drift } }),
        false,
      );
    }
    assert.equal(
      shellPassed(route, { ...proof, interrupted: true, guard }),
      false,
    );
  }
});

void test("each group completes both helper comparisons before a later group starts", () => {
  const groups = [["maximize", "close"], ["switch"]];
  const runs = [...productTrials(groups, 2)];
  assert.deepEqual(
    runs.map((r) => [r.index, r.normalBuild, r.iteration]),
    [
      [0, false, 1],
      [0, false, 2],
      [0, true, 1],
      [0, true, 2],
      [1, false, 1],
      [1, false, 2],
      [1, true, 1],
      [1, true, 2],
    ],
  );
  for (const entry of runs)
    assert.deepEqual(entry.selectedCases, groups[entry.index]);
  assert.deepEqual(
    [...productTrials([null], 1)].map((r) => r.normalBuild),
    [false, true],
  );
});

void test("switching helper copies must verify the measured binary on every install", async () => {
  const dir = mkdtempSync(join(tmpdir(), "paired-helpers-"));
  const helper = join(dir, "active");
  function fake(name: string) {
    const path = join(dir, name);
    mkdirSync(path);
    writeFileSync(join(path, "WindowObserver.dll"), name);
    return path;
  }
  const dllHash = (name: string) =>
    createHash("sha256").update(name).digest("hex");
  try {
    const testHelper = fake("test");
    const normalHelper = fake("normal");
    const identity = {
      testHelperSha256: dllHash("test"),
      normalHelperSha256: dllHash("normal"),
    };
    const files = { helper, normalHelper, testHelper, identity };
    mkdirSync(helper);
    writeFileSync(join(testHelper, "only-test"), "");
    for (const normal of [false, true, false, true]) {
      await stageHelper(files, normal);
      assert.equal(
        readFileSync(join(helper, "WindowObserver.dll"), "utf8"),
        normal ? "normal" : "test",
      );
      assert.equal(existsSync(join(helper, "only-test")), !normal);
    }
    writeFileSync(join(normalHelper, "WindowObserver.dll"), "test");
    await assert.rejects(stageHelper(files, true), /helper-copy-mismatch/);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

void test("the common regression batches have no duplicate or conditional side-effect routes", () => {
  const names = regressionBatches.flat();
  assert.equal(new Set(names).size, names.length);
  assert.deepEqual(names, selectWindowsE2ECases(names.join(",")));
  for (const action of [
    "taskbar-cold",
    "chrome-tab",
    "move-left",
    "move-unaligned",
  ])
    assert.ok(!names.includes(action));
  for (const action of [
    "switch-twice",
    "switch-escape",
    "switch-return",
    "taskbar",
    "taskbar-click",
    "background-min-max",
    "select-layout",
  ])
    assert.ok(names.includes(action));
});

void test("a single W04 must prove the second Win+Down joined the first result", () => {
  const measurement = {
    os: { matched: true },
    events: {
      mouseCount: 0,
      keyCount: 8,
      repressedAfterRestore: true,
      minimizes: 1,
      switches: 1,
    },
  };
  const trial = { ...detected, caseId: "S04-repeat", classified: { W04: 1 } };
  for (const joined of [1, 0, undefined, 2]) {
    const nativeDiagnostics = { ...hookProof(8, 0), W04RepeatJoined: joined };
    assert.equal(
      compareTrial(
        "minimize-repeat",
        measurement,
        { ...trial, nativeDiagnostics },
        false,
      ),
      joined === 1 ? null : "minimize-series-unconfirmed",
    );
  }
  for (const joined of [0, 1]) {
    const nativeDiagnostics = {
      ...hookProof(8, 0, true),
      W04RepeatJoined: joined,
    };
    assert.equal(
      compareTrial(
        "minimize-repeat",
        measurement,
        { ...excluded, caseId: "S04-repeat", nativeDiagnostics },
        true,
      ),
      joined === 0 ? null : "minimize-series-unconfirmed",
    );
  }
});

function splitReduction() {
  const events = {
    mouseCount: 0,
    keyCount: 8,
    repressedAfterRestore: true,
    minimizes: 1,
    switches: 1,
    minimizeFollowedPress: true,
    matchingDeparture: false,
  };
  const measurement = { os: { matched: true }, events };
  const trial = {
    ...detected,
    caseId: "S04-repeat",
    nativeDiagnostics: {
      ...hookProof(8, 0),
      W04DepartureTickMismatch: 1,
      W04RepeatJoined: 0,
    },
    candidates: 2,
    classified: { W04: 2 },
  };
  return { events, measurement, trial };
}

void test("two W04 results after a real re-press remain a failure and require both departure events to diagnose", () => {
  const { events, measurement, trial } = splitReduction();
  assert.equal(
    compareTrial("minimize-repeat", measurement, trial, false),
    "minimize-departure-tick-mismatch",
  );
  assert.equal(
    compareTrial(
      "minimize-repeat",
      measurement,
      { ...trial, nativeDiagnostics: hookProof(8, 0) },
      false,
    ),
    "detection-mismatch",
  );
  for (const missing of [
    { minimizeFollowedPress: false },
    { switches: 0 },
    { matchingDeparture: true },
  ])
    assert.equal(
      compareTrial(
        "minimize-repeat",
        { ...measurement, events: { ...events, ...missing } },
        trial,
        false,
      ),
      "detection-mismatch",
    );
  assert.equal(
    compareTrial("minimize-repeat", measurement, trial, true),
    "unexpected-detection",
  );
});

void test("two W04 results can only be attributed to a tied press with both clocks agreeing", () => {
  const { events, measurement, trial } = splitReduction();
  const tied = {
    ...trial,
    nativeDiagnostics: {
      ...hookProof(8, 0),
      W04StartTiedToPress: 1,
      W04RepeatJoined: 0,
    },
  };
  const repressed = {
    ...events,
    minimizeFollowedPress: false,
    samePressTick: true,
  };
  assert.equal(
    compareTrial(
      "minimize-repeat",
      { ...measurement, events: repressed },
      tied,
      false,
    ),
    "minimize-press-tick-tied",
  );
  for (const mismatch of [
    { samePressTick: false },
    { minimizes: 2 },
    { minimizeFollowedPress: true },
  ])
    assert.equal(
      compareTrial(
        "minimize-repeat",
        { ...measurement, events: { ...repressed, ...mismatch } },
        tied,
        false,
      ),
      "detection-mismatch",
    );
});

void test("mouse exclusions require delivery to the test helper and no admission in production", () => {
  for (const [received, normal, expected] of [
    [2, false, null],
    [0, true, null],
    [1, false, "helper-input-mismatch"],
    [0, false, "helper-input-mismatch"],
    [2, true, "helper-input-mismatch"],
    [undefined, true, "helper-input-mismatch"],
  ] as const) {
    const trial = {
      ...excluded,
      caseId: "N01-same",
      nativeDiagnostics: { ...hookProof(0, 2), E2EMouseProcessed: received },
    };
    assert.equal(compareTrial("same-click", maximize, trial, normal), expected);
  }
});

void test("Escape must itself cancel the pending switch, not arrive after cancellation", () => {
  const events = {
    mouseCount: 0,
    keyCount: 6,
    tabCount: 1,
    switcher: "XamlExplorerHostIslandWindow",
  };
  const result = (esc: number) =>
    compareTrial(
      "switch-escape",
      { os: { matched: true }, events },
      {
        ...excluded,
        caseId: "N01-escape",
        nativeDiagnostics: {
          ...hookProof(6, 0),
          W01Started: 1,
          W01TabDown: 1,
          W01Released: 0,
          W01Cancelled: 1,
          W01EscapeCancelled: esc,
          W01Completed: 0,
        },
      },
      false,
    );
  assert.equal(result(1), null);
  assert.equal(result(0), "switch-proof-mismatch");
});

void test("taskbar controls distinguish modifier and empty-slot rejection from a missing snapshot", () => {
  for (const [name, id, keys, chord, reason] of [
    [
      "taskbar-modifier",
      "N12-modifier",
      6,
      "W12KeyChordRejected",
      "W12ModifierRejected",
    ],
    [
      "taskbar-empty",
      "N12-empty",
      4,
      "W12KeyChordAccepted",
      "W12EmptySlotRejected",
    ],
  ] as const) {
    const events = { mouseCount: 0, keyCount: keys, switches: 1 };
    const base = {
      ...hookProof(keys, 0),
      W12KeyChordAccepted: 0,
      W12KeyChordRejected: 0,
      W12ResultConfirmed: 0,
      W12ModifierRejected: 0,
      W12EmptySlotRejected: 0,
      W12SnapshotRejected: Number(id === "N12-empty"),
      [chord]: 1,
      [reason]: 1,
    };
    const result = (override: Record<string, number>) =>
      compareTrial(
        name,
        { os: { matched: true }, events },
        {
          ...excluded,
          caseId: id,
          nativeDiagnostics: { ...base, ...override },
        },
        false,
      );
    assert.equal(result({}), null);
    for (const missing of [
      { [reason]: 0 },
      { [chord]: 0 },
      { W12ResultConfirmed: 1 },
    ])
      assert.equal(result(missing), "taskbar-proof-mismatch");
  }
});

void test("production exclusion needs evidence at the input hook before filtering", () => {
  for (const observed of [undefined, 0, 1, 2, 3]) {
    const nativeDiagnostics = {
      InjectedButtonObserved: observed,
      InjectedKeyObserved: 0,
      E2EMouseProcessed: 0,
      E2EKeyProcessed: 0,
    };
    const trial = { ...excluded, nativeDiagnostics };
    assert.equal(
      compareTrial("maximize", maximize, trial, true),
      observed === 2 ? null : "helper-input-mismatch",
    );
  }
});

void test("a read-only route inventory is never evidence of a successful action", () => {
  const displays = {
    count: 2,
    aligned: false,
    available: ["move-unaligned"],
    unavailable: ["move-left"],
  };
  const blockedTools = { "task-manager": "task-manager-elevation-boundary" };
  const report = {};
  const data = { displays, blockedTools };
  const stdout = JSON.stringify({ state: "preexisting-shell-surface", data });
  assert.throws(
    () => checkReadiness({ code: 2, stdout }, report),
    /preexisting-shell-surface/,
  );
  assert.deepEqual(report, data);
  const unknown = {
    displays,
    blockedTools: { settings: "system-query-unavailable" },
  };
  const partial = {};
  assert.throws(
    () =>
      checkReadiness(
        {
          code: 2,
          stdout: JSON.stringify({
            state: "system-query-unavailable",
            data: unknown,
          }),
        },
        partial,
      ),
    { message: "system-query-unavailable", status: "unavailable" },
  );
  assert.deepEqual(partial, unknown);
  const clear = {};
  checkReadiness(
    { code: 0, stdout: JSON.stringify({ state: "ready", data }) },
    clear,
  );
  assert.deepEqual(clear, data);
  for (const broken of [
    { code: 1, stdout: JSON.stringify({ state: "ready", data }) },
    { code: 0, stdout: "invalid" },
    { code: 0, stdout },
  ])
    assert.throws(() => checkReadiness(broken, {}));
});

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
