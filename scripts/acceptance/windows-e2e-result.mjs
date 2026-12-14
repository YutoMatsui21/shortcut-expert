export const cases = {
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
  "background-max": {
    caseId: "I152-WinForms-normal-maximize",
    operations: ["W01", "W03"],
    origin: "mouse",
    hooks: [2, 0],
    event: "recipientLocations",
  },
  "background-min": {
    caseId: "I152-WinForms-normal-minimize",
    operations: ["W01", "W04"],
    origin: "mouse",
    hooks: [2, 0],
    event: "minimizes",
    switched: true,
  },
  "taskbar-click": {
    caseId: "P12m",
    operations: ["W12"],
    origin: "mouse",
    hooks: [2, 0],
    event: "switches",
  },
  "compound-max": {
    caseId: "C03-two-displays",
    operations: ["W02", "W03"],
    origin: "mouse",
    hooks: [2, 0],
    event: "locations",
  },
  "compound-quarter": {
    caseId: "C07-two-displays",
    operations: ["W02", "W07"],
    origin: "mouse",
    hooks: [2, 0],
    event: "locations",
  },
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
Object.assign(cases, advancedCases);

export function selectWindowsE2ECases(selection) {
  if (selection === "--advanced") return Object.keys(advancedCases);
  if (!selection?.startsWith("--case=")) return null;
  const selected = selection.slice(7).split(",");
  return selected.every((action) => Object.hasOwn(cases, action))
    ? selected
    : null;
}

export function fixtureTaskbarSlot(elements, appId, pointer = false) {
  const slots = taskbarButtons(elements);
  if (!slots) return 0;
  if (new Set(slots.map(({ id }) => id)).size !== slots.length) return 0;
  slots.sort((a, b) => a.x - b.x);
  if (slots.some((item, index) => index > 0 && slots[index - 1].end > item.x))
    return 0;
  const slot =
    slots.findIndex(({ id }) => id.slice(6).trim() === appId.toLowerCase()) + 1;
  if (slot === 0 || slot > 10) return 0;
  const item = slots[slot - 1];
  if (!pointer) return slot;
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

function operatingSystemMatches(sample, { os, events }) {
  if (!os.matched) return false;
  if (sample.switched && !events.switchedBeforeMinimize) return false;
  const hooks = [events.mouseCount, events.keyCount];
  if (!sample.hooks.every((count, i) => count === hooks[i])) return false;
  if (sample.endpoint && !(events.dragEndpointReached && events.crossedMonitor))
    return false;
  if (
    sample.switcher &&
    (!events.switcher || events.switcher === "ForegroundStaging")
  )
    return false;
  return !sample.event || events[sample.event] > 0;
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

export function compareTrial(action, measurement, trial, normalBuild) {
  const sample = cases[action];
  if (!operatingSystemMatches(sample, measurement))
    return "os-evidence-mismatch";
  if (!trial.valid || trial.caseId !== sample.caseId)
    return "invalid-product-trial";
  const expected = operations(sample);
  if (normalBuild || expected.length === 0)
    return excluded(trial) ? null : "unexpected-detection";
  return detected(trial, expected) ? null : "detection-mismatch";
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
