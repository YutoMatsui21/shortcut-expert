function mouse(caseId, operation, event = "locations", clicks = 1) {
  return { caseId, operation, origin: "mouse", hooks: [clicks * 2, 0], event };
}

function key(caseId, operation, count = 4, event = "locations") {
  return { caseId, operation, origin: "key", hooks: [0, count], event };
}

function moved(caseId, operation) {
  return {
    caseId,
    operations: ["W02", operation],
    origin: "mouse",
    hooks: [2, 0],
    event: "locations",
  };
}

function inactiveCaption(application, kind) {
  const maximize = kind === "normal-maximize";
  return {
    caseId: `I152-${application}-${kind}`,
    operations: ["W01", maximize ? "W03" : "W04"],
    origin: "mouse",
    hooks: [2, 0],
    event: maximize ? "recipientLocations" : "minimizes",
    switched: !maximize,
    browser: application === "Chrome",
  };
}

const primaryCases = {
  "chrome-tab": { caseId: "N01-tab", hooks: [2, 0], tabs: 2 },
  "chrome-tab-close": { caseId: "N11-tab", hooks: [2, 0], tabs: 1 },
  "chrome-max": inactiveCaption("Chrome", "normal-maximize"),
  "chrome-min": inactiveCaption("Chrome", "normal-minimize"),
  "chrome-min-max": inactiveCaption("Chrome", "maximized-minimize"),
  "move-drag-unknown": mouse("P02m-unknown", "W02"),
  "compound-max-left": moved("C03-left", "W03"),
  "compound-max-right": moved("C03-right", "W03"),
  "compound-max-unknown-left": moved("C03-unknown-left", "W03"),
  "compound-max-unknown-right": moved("C03-unknown-right", "W03"),
  "compound-quarter-left": moved("C07-left", "W07"),
  "compound-quarter-right": moved("C07-right", "W07"),
  "compound-quarter-unknown": moved("C07-unknown", "W07"),
  "task-view": { caseId: "N10", hooks: [0, 6] },
  "snap-layout": { caseId: "N08", hooks: [0, 6] },
  "select-layout": { caseId: "N-layout", hooks: [0, 8], event: "locations" },
  "close-dialog": { caseId: "N11-dialog", hooks: [0, 4] },
  "switch-return": {
    caseId: "N01-return",
    hooks: [0, 6],
    switcher: true,
    cycle: true,
  },
  "background-min-max": {
    caseId: "I152-WinForms-maximized-minimize",
    operations: ["W01", "W04"],
    origin: "mouse",
    hooks: [2, 0],
    event: "minimizes",
    switched: true,
  },
  "taskbar-cold": { ...mouse("P12m", "W12", "switches"), launch: true },
  "maximize-key": key("P03k", "W03"),
  "maximize-double": mouse("S03-double", "W03", "locations", 2),
  "maximize-drag": mouse("S03-drag", "W03"),
  "restore-button": mouse("P04m", "W04"),
  "restore-double": mouse("S04-double", "W04", "locations", 2),
  minimize: mouse("S04-min-normal", "W04", "minimizes"),
  "minimize-max": mouse("S04-min-max", "W04", "minimizes"),
  "minimize-repeat": {
    ...key("S04-repeat", "W04", 8, "minimizes"),
    repeat: true,
  },
  "close-button": mouse("P11m", "W11", "closes"),
  "snap-drag-left": mouse("P06m-left", "W06"),
  "snap-drag-right": mouse("P06m-right", "W06"),
  "quarter-left-bottom": mouse("P07m-left-bottom", "W07"),
  "quarter-right": mouse("P07m-right-top", "W07"),
  "quarter-right-bottom": mouse("P07m-right-bottom", "W07"),
  "quarter-key-left-bottom": key("P07k-left-bottom", "W07", 6),
  "quarter-key-right": key("P07k-right-top", "W07", 6),
  "quarter-key-right-bottom": key("P07k-right-bottom", "W07", 6),
  "move-unaligned-left": key("P02k-unknown-left", "W02", 6),
  "move-drag": mouse("P02m-two-displays", "W02"),
  "move-left": key("P02k-left", "W02", 6),
  "move-drag-left": mouse("P02m-left", "W02"),
  "move-drag-right": mouse("P02m-right", "W02"),
  "same-click": { caseId: "N01-same", hooks: [2, 0] },
  "taskbar-empty": { caseId: "N12-empty", hooks: [0, 4] },
  "taskbar-modifier": {
    caseId: "N12-modifier",
    hooks: [0, 6],
    event: "switches",
  },
  "snap-cancel": {
    caseId: "N67-cancel",
    hooks: [2, 2],
    event: "locations",
    sameScreenEndpoint: true,
  },
  maximize: {
    caseId: "P03m",
    operation: "W03",
    origin: "mouse",
    hooks: [2, 0],
    event: "locations",
  },
  close: {
    caseId: "P11k",
    operation: "W11",
    origin: "key",
    hooks: [0, 4],
    event: "closes",
  },
  right: { caseId: "N01-same", operation: null, hooks: [2, 0] },
  double: { caseId: "N01-same", operation: null, hooks: [4, 0] },
  switch: {
    caseId: "P01k",
    switcher: true,
    operation: "W01",
    origin: "key",
    hooks: [0, 4],
    event: "switches",
  },
  "move-right": {
    caseId: "P02k-right",
    operation: "W02",
    origin: "key",
    hooks: [0, 6],
    event: "locations",
  },
  "move-unaligned": {
    caseId: "P02k-unknown-right",
    operation: "W02",
    origin: "key",
    hooks: [0, 6],
    event: "locations",
  },
  restore: {
    caseId: "P04k",
    operation: "W04",
    origin: "key",
    hooks: [0, 4],
    event: "locations",
  },
  "snap-left": {
    caseId: "P06k-left",
    operation: "W06",
    origin: "key",
    hooks: [0, 4],
    event: "locations",
  },
  "snap-right": {
    caseId: "P06k-right",
    operation: "W06",
    origin: "key",
    hooks: [0, 4],
    event: "locations",
  },
  "quarter-left": {
    caseId: "P07m-left-top",
    operation: "W07",
    origin: "mouse",
    hooks: [2, 0],
    event: "locations",
  },
  taskbar: {
    caseId: "P12k",
    operation: "W12",
    origin: "key",
    hooks: [0, 4],
    event: "switches",
  },
};

export const advancedCases = {
  "quarter-key": {
    caseId: "P07k-left-top",
    operations: ["W07"],
    origin: "key",
    hooks: [0, 6],
    event: "locations",
  },
  "switch-twice": {
    caseId: "S01-multi",
    operations: ["W01"],
    origin: "key",
    hooks: [0, 6],
    event: "switches",
    switcher: true,
  },
  "switch-escape": { caseId: "N01-escape", hooks: [0, 6], switcher: true },
  "background-click": {
    caseId: "P01m",
    operations: ["W01"],
    origin: "mouse",
    hooks: [2, 0],
    event: "switches",
  },
  "background-max": inactiveCaption("WinForms", "normal-maximize"),
  "background-min": inactiveCaption("WinForms", "normal-minimize"),
  "taskbar-click": {
    caseId: "P12m",
    operations: ["W12"],
    origin: "mouse",
    hooks: [2, 0],
    event: "switches",
  },
  "compound-max": moved("C03-two-displays", "W03"),
  "compound-quarter": moved("C07-two-displays", "W07"),
  "drag-return": {
    caseId: "N02-return",
    hooks: [2, 0],
    event: "locations",
    endpoint: true,
  },
  "drag-cancel": {
    caseId: "N02-cancel",
    hooks: [2, 2],
    event: "locations",
    endpoint: true,
  },
};
export const cases = { ...primaryCases, ...advancedCases };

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

export function fixtureTaskbarSlot(
  elements,
  appId,
  pointer = false,
  empty = false,
) {
  const slots = orderedSlots(elements);
  if (!slots) return 0;
  if (empty) return slots.length > 0 && slots.length < 10 ? 10 : 0;
  const slot =
    slots.findIndex(({ id }) => id.slice(6).trim() === appId.toLowerCase()) + 1;
  if (slot === 0 || slot > 10) return 0;
  return pointer ? slotCenter(slots[slot - 1], slot) : slot;
}

function orderedSlots(elements) {
  const slots = taskbarButtons(elements);
  if (!slots) return null;
  if (new Set(slots.map(({ id }) => id)).size !== slots.length) return null;
  slots.sort((a, b) => a.x - b.x);
  if (slots.some((item, index) => index > 0 && slots[index - 1].end > item.x))
    return null;
  return slots;
}

function slotCenter(item, slot) {
  if (!Number.isFinite(item.y) || !(item.height > 0)) return 0;
  return {
    slot,
    x: Math.floor((item.x + item.end) / 2),
    y: Math.floor(item.y + item.height / 2),
  };
}

function taskbarButtons(elements) {
  if (!Array.isArray(elements)) return null;
  const nodes = expandTree(elements);
  if (nodes.some(incompleteTaskbarNode)) return null;
  const slots = nodes.map(readTaskbarButton).filter((slot) => slot !== null);
  return slots.includes(false) ? null : slots;
}

function expandTree(elements) {
  const pending = [...elements];
  for (const element of pending) pending.push(...(element.children ?? []));
  return pending;
}

function incompleteTaskbarNode(element) {
  if (element.hasMoreChildren) return true;
  return (
    element.isOffscreen === false &&
    element.automationId?.toLowerCase().includes("overflow")
  );
}

function readTaskbarButton(element) {
  const id = element.automationId?.toLowerCase() ?? "";
  const app = id.startsWith("appid:");
  const button =
    element.className?.toLowerCase().includes("tasklistbutton") ?? false;
  if (app !== button) return false;
  if (!app) return null;
  if (!usableTaskbarButton(element)) return false;
  return {
    id,
    x: element.x,
    end: element.x + element.width,
    y: element.y,
    height: element.height,
  };
}

function usableTaskbarButton({ isOffscreen, isEnabled, x, width }) {
  return (
    isOffscreen === false &&
    isEnabled === true &&
    Number.isFinite(x) &&
    width > 0
  );
}

function tabStateMatches(sample, os) {
  if (!sample.tabs) return true;
  if (os.beforeCount !== 2 || os.afterCount !== sample.tabs) return false;
  return sample.tabs !== 2 || os.selectionChanged === true;
}

function dragMatches(sample, events) {
  if (sample.endpoint)
    return events.dragEndpointReached && events.crossedMonitor === true;
  if (sample.sameScreenEndpoint)
    return events.dragEndpointReached && events.crossedMonitor === false;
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

function operations(sample) {
  return sample.operations ?? (sample.operation ? [sample.operation] : []);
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
  const expected = operations(sample);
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
  if (
    proof?.InjectedKeyObserved !== events.keyCount ||
    proof.InjectedButtonObserved !== events.mouseCount
  )
    return false;
  return (
    proof.E2EKeyProcessed === (normalBuild ? 0 : events.keyCount) &&
    proof.E2EMouseProcessed === (normalBuild ? 0 : events.mouseCount)
  );
}

function taskbarEvidenceProblem(id, proof) {
  if (id !== "N12-empty" && id !== "N12-modifier") return null;
  const empty = id === "N12-empty";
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
      for (const operation of operations(sample)) {
        const count = expected.get(operation) ?? { mouse: 0, key: 0 };
        count[sample.origin]++;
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
