import {
  automationInputCases,
  finalInputCases,
} from "../../src/validation/acceptance/final-input-cases.ts";

const acceptanceCases = new Map(
  [...finalInputCases, ...automationInputCases].map((definition) => [
    definition.id,
    definition,
  ]),
);

// The acceptance cases own product expectations. Each route adds evidence
// about the input and Windows state needed to prove the operation occurred.
function route(caseId, hooks, event = "locations", evidence = {}) {
  const definition = acceptanceCases.get(caseId);
  if (!definition) throw new Error(`Unknown E2E acceptance case: ${caseId}`);
  return { caseId, hooks, event, ...evidence, definition };
}

export const cases = {
  "chrome-tab": route("N01-tab", [2, 0], null, { tabs: 2 }),
  "chrome-tab-close": route("N11-tab", [2, 0], null, { tabs: 1 }),
  "chrome-max": route(
    "I152-Chrome-normal-maximize",
    [2, 0],
    "recipientLocations",
    { switched: false, browser: true },
  ),
  "chrome-min": route("I152-Chrome-normal-minimize", [2, 0], "minimizes", {
    switched: true,
    browser: true,
  }),
  "chrome-min-max": route(
    "I152-Chrome-maximized-minimize",
    [2, 0],
    "minimizes",
    { switched: true, browser: true },
  ),
  "move-drag-unknown": route("P02m-unknown", [2, 0]),
  "compound-max-left": route("C03-left", [2, 0]),
  "compound-max-right": route("C03-right", [2, 0]),
  "compound-max-unknown-left": route("C03-unknown-left", [2, 0]),
  "compound-max-unknown-right": route("C03-unknown-right", [2, 0]),
  "compound-quarter-left": route("C07-left", [2, 0]),
  "compound-quarter-right": route("C07-right", [2, 0]),
  "compound-quarter-unknown": route("C07-unknown", [2, 0]),
  "task-view": route("N10", [0, 6], null),
  "snap-layout": route("N08", [0, 6], null),
  "select-layout": route("N-layout", [0, 8]),
  "close-dialog": route("N11-dialog", [0, 4], null),
  "switch-return": route("N01-return", [0, 6], null, {
    switcher: true,
    cycle: true,
  }),
  "background-min-max": route(
    "I152-WinForms-maximized-minimize",
    [2, 0],
    "minimizes",
    { switched: true },
  ),
  "taskbar-cold": route("P12m", [2, 0], "switches", { launch: true }),
  "maximize-key": route("P03k", [0, 4]),
  "maximize-double": route("S03-double", [4, 0]),
  "maximize-drag": route("S03-drag", [2, 0]),
  "restore-button": route("P04m", [2, 0]),
  "restore-double": route("S04-double", [4, 0]),
  minimize: route("S04-min-normal", [2, 0], "minimizes"),
  "minimize-max": route("S04-min-max", [2, 0], "minimizes"),
  "minimize-repeat": route("S04-repeat", [0, 8], "minimizes", { repeat: true }),
  "close-button": route("P11m", [2, 0], "closes"),
  "snap-drag-left": route("P06m-left", [2, 0]),
  "snap-drag-right": route("P06m-right", [2, 0]),
  "quarter-left-bottom": route("P07m-left-bottom", [2, 0]),
  "quarter-right": route("P07m-right-top", [2, 0]),
  "quarter-right-bottom": route("P07m-right-bottom", [2, 0]),
  "quarter-key-left-bottom": route("P07k-left-bottom", [0, 6]),
  "quarter-key-right": route("P07k-right-top", [0, 6]),
  "quarter-key-right-bottom": route("P07k-right-bottom", [0, 6]),
  "move-unaligned-left": route("P02k-unknown-left", [0, 6]),
  "move-drag": route("P02m-two-displays", [2, 0]),
  "move-left": route("P02k-left", [0, 6]),
  "move-drag-left": route("P02m-left", [2, 0]),
  "move-drag-right": route("P02m-right", [2, 0]),
  "same-click": route("N01-same", [2, 0], null),
  "taskbar-empty": route("N12-empty", [0, 4], null),
  "taskbar-modifier": route("N12-modifier", [0, 6], "switches"),
  "snap-cancel": route("N67-cancel", [2, 2], "locations", {
    sameScreenEndpoint: true,
  }),
  maximize: route("P03m", [2, 0]),
  close: route("P11k", [0, 4], "closes"),
  right: route("N01-same", [2, 0], null),
  double: route("N01-same", [4, 0], null),
  switch: route("P01k", [0, 4], "switches", { switcher: true }),
  "move-right": route("P02k-right", [0, 6]),
  "move-unaligned": route("P02k-unknown-right", [0, 6]),
  restore: route("P04k", [0, 4]),
  "snap-left": route("P06k-left", [0, 4]),
  "snap-right": route("P06k-right", [0, 4]),
  "quarter-left": route("P07m-left-top", [2, 0]),
  taskbar: route("P12k", [0, 4], "switches"),
  "quarter-key": route("P07k-left-top", [0, 6]),
  "switch-twice": route("S01-multi", [0, 6], "switches", { switcher: true }),
  "switch-escape": route("N01-escape", [0, 6], null, { switcher: true }),
  "background-click": route("P01m", [2, 0], "switches"),
  "background-max": route(
    "I152-WinForms-normal-maximize",
    [2, 0],
    "recipientLocations",
    { switched: false, browser: false },
  ),
  "background-min": route(
    "I152-WinForms-normal-minimize",
    [2, 0],
    "minimizes",
    { switched: true, browser: false },
  ),
  "taskbar-click": route("P12m", [2, 0], "switches"),
  "compound-max": route("C03-two-displays", [2, 0]),
  "compound-quarter": route("C07-two-displays", [2, 0]),
  "drag-return": route("N02-return", [2, 0], "locations", { endpoint: true }),
  "drag-cancel": route("N02-cancel", [2, 2], "locations", { endpoint: true }),
};

export const regressionBatches = [
  [
    "maximize",
    "maximize-key",
    "maximize-double",
    "maximize-drag",
    "minimize",
    "minimize-max",
  ],
  ["close", "close-button", "close-dialog", "right", "double", "same-click"],
  ["restore", "restore-button", "restore-double"],
  ["switch", "switch-twice", "switch-escape", "switch-return"],
  [
    "background-click",
    "background-max",
    "background-min",
    "background-min-max",
  ],
  [
    "snap-left",
    "snap-right",
    "snap-drag-left",
    "snap-drag-right",
    "snap-cancel",
  ],
  [
    "quarter-key",
    "quarter-key-left-bottom",
    "quarter-key-right",
    "quarter-key-right-bottom",
  ],
  [
    "quarter-left",
    "quarter-left-bottom",
    "quarter-right",
    "quarter-right-bottom",
  ],
  ["task-view", "snap-layout", "select-layout"],
  ["taskbar", "taskbar-click", "taskbar-modifier"],
];

// Finish both controls of a short group before risking interruption in a
// later group. Keep consecutive repeats together on the same helper.
export function* productTrials(groups, repeat) {
  for (const [index, selectedCases] of groups.entries()) {
    for (const normalBuild of [false, true]) {
      for (let iteration = 1; iteration <= repeat; iteration++)
        yield { index, selectedCases, normalBuild, iteration };
    }
  }
}

export function selectWindowsE2ECases(names) {
  const selected = names.split(",");
  return selected.every((action) => Object.hasOwn(cases, action))
    ? selected
    : null;
}

function tabStateMatches(sample, os) {
  if (!sample.tabs) return true;
  if (os.beforeCount !== 2 || os.afterCount !== sample.tabs) return false;
  return sample.tabs !== 2 || os.selectionChanged === true;
}

function dragMatches(sample, events) {
  if (sample.endpoint || sample.sameScreenEndpoint)
    return (
      events.dragEndpointReached && events.crossedMonitor === !!sample.endpoint
    );
  return true;
}

function transitionMatches(sample, events) {
  return [
    !sample.browser || events.foregroundConfirmed === true,
    !sample.launch || events.launched === true,
    !sample.repeat || events.repressedAfterRestore === true,
    !sample.switched || events.switchedBeforeMinimize === true,
  ].every(Boolean);
}

function eventMatches(sample, events) {
  if (
    sample.switcher &&
    !["XamlExplorerHostIslandWindow", "MultitaskingViewFrame"].includes(
      events.switcher,
    )
  )
    return false;
  return !sample.event || events[sample.event] > 0;
}

function hookCountsMatch(sample, events) {
  const [mouse, keys] = sample.hooks;
  if (events.mouseCount !== mouse) return false;
  if (!sample.cycle) return keys === events.keyCount;
  return (
    boundedCycle(events.tabCount) && events.keyCount === 2 + 2 * events.tabCount
  );
}

function boundedCycle(tabs) {
  return Number.isInteger(tabs) && tabs >= 2 && tabs <= 16;
}

function operatingSystemMatches(sample, { os, events }) {
  return [
    os.matched === true,
    hookCountsMatch(sample, events),
    tabStateMatches(sample, os),
    dragMatches(sample, events),
    transitionMatches(sample, events),
    eventMatches(sample, events),
  ].every(Boolean);
}

function excluded(trial) {
  const counts = [
    Object.keys(trial.counts).length,
    trial.notificationRequests,
    trial.candidates,
  ];
  return counts.every((count) => count === 0);
}

function detected(trial, expected) {
  return [
    trial.recordsPassed,
    trial.notificationRequestPassed,
    trial.candidates === 1,
    Object.keys(trial.classified).length === expected.length,
    expected.every((operation) => trial.classified[operation] === 1),
  ].every(Boolean);
}

function splitMinimize(events, trial) {
  if (trial.classified.W04 !== 2 || events.minimizes !== 1) return null;
  if (tiedToPress(events, trial.nativeDiagnostics))
    return "minimize-press-tick-tied";
  return departureMismatch(events, trial.nativeDiagnostics)
    ? "minimize-departure-tick-mismatch"
    : null;
}

function tiedToPress(events, diagnostics) {
  return (
    events.samePressTick === true &&
    events.minimizeFollowedPress === false &&
    diagnostics?.W04StartTiedToPress === 1
  );
}

function departureMismatch(events, diagnostics) {
  return (
    events.minimizeFollowedPress === true &&
    events.switches === 1 &&
    events.matchingDeparture === false &&
    diagnostics?.W04DepartureTickMismatch === 1
  );
}

export function compareTrial(action, measurement, trial, normalBuild) {
  const sample = cases[action];
  if (!operatingSystemMatches(sample, measurement))
    return "os-evidence-mismatch";
  if (!trial.valid || trial.caseId !== sample.caseId)
    return "invalid-product-trial";
  const expected = sample.definition.records;
  if (normalBuild || expected.length === 0) {
    if (!excluded(trial)) return "unexpected-detection";
    return inputEvidenceProblem(sample, measurement.events, trial, normalBuild);
  }
  return (
    inputEvidenceProblem(sample, measurement.events, trial, false) ??
    recordedResult(sample, measurement.events, trial, expected)
  );
}

function inputEvidenceProblem(sample, events, trial, normalBuild) {
  if (!helperInputMatches(events, trial, normalBuild))
    return "helper-input-mismatch";
  if (normalBuild) {
    if (sample.repeat && trial.nativeDiagnostics.W04RepeatJoined !== 0)
      return "minimize-series-unconfirmed";
    return null;
  }
  if (!sample.switcher)
    return taskbarEvidenceProblem(sample.caseId, trial.nativeDiagnostics);
  return switchVerified(sample, events, trial.nativeDiagnostics)
    ? null
    : "switch-proof-mismatch";
}

function helperInputMatches(events, trial, normalBuild) {
  const proof = trial.nativeDiagnostics;
  const { keyCount, mouseCount } = events;
  const [keysProcessed, buttonsProcessed] = normalBuild
    ? [0, 0]
    : [keyCount, mouseCount];
  return [
    proof?.InjectedKeyObserved === keyCount,
    proof?.InjectedButtonObserved === mouseCount,
    proof?.E2EKeyProcessed === keysProcessed,
    proof?.E2EMouseProcessed === buttonsProcessed,
  ].every(Boolean);
}

const rejectedTaskbarChords = new Map([
  ["N12-empty", true],
  ["N12-modifier", false],
]);

function taskbarEvidenceProblem(id, proof) {
  const empty = rejectedTaskbarChords.get(id);
  if (empty === undefined) return null;
  const expected = {
    W12KeyChordAccepted: Number(empty),
    W12KeyChordRejected: Number(!empty),
    W12ModifierRejected: Number(!empty),
    W12SnapshotRejected: Number(empty),
    W12EmptySlotRejected: Number(empty),
    W12ResultConfirmed: 0,
  };
  return Object.entries(expected).every(
    ([name, value]) => proof[name] === value,
  )
    ? null
    : "taskbar-proof-mismatch";
}

function switchVerified(sample, events, diagnostics) {
  if (
    diagnostics?.W01Started !== 1 ||
    diagnostics.W01TabDown !== events.tabCount
  )
    return false;
  if (sample.caseId === "N01-escape")
    return events.tabCount === 1 && escapeVerified(diagnostics);
  if (diagnostics.W01Released !== 1) return false;
  return sample.cycle
    ? returnedToSource(diagnostics)
    : switched(sample, events, diagnostics);
}

function escapeVerified(diagnostics) {
  return (
    diagnostics.W01Released === 0 &&
    diagnostics.W01Completed === 0 &&
    diagnostics.W01Cancelled === 1 &&
    diagnostics.W01EscapeCancelled === 1
  );
}

function returnedToSource(diagnostics) {
  return diagnostics.W01FinalSame === 1 && diagnostics.W01Completed === 0;
}

function switched(sample, events, diagnostics) {
  return (
    diagnostics.W01Completed === 1 &&
    events.tabCount === sample.hooks[1] / 2 - 1
  );
}

function recordedResult(sample, events, trial, expected) {
  if (sample.repeat && trial.candidates === 2)
    return splitMinimize(events, trial) ?? "detection-mismatch";
  if (!detected(trial, expected)) return "detection-mismatch";
  if (sample.repeat && trial.nativeDiagnostics.W04RepeatJoined !== 1)
    return "minimize-series-unconfirmed";
  return null;
}

export function persistedCountsMatch(
  rows,
  normalBuild,
  actions = ["maximize", "close"],
) {
  const expected = new Map();
  if (!normalBuild) {
    for (const action of actions) {
      const sample = cases[action];
      for (const operation of sample.definition.records) {
        const count = expected.get(operation) ?? { mouse: 0, key: 0 };
        count[sample.definition.origin]++;
        expected.set(operation, count);
      }
    }
  }
  return (
    rows.length === expected.size &&
    rows.every(({ operation, mouse, key }) => {
      const count = expected.get(operation);
      return count?.mouse === mouse && count.key === key;
    })
  );
}
