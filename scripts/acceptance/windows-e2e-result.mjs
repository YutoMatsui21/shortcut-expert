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

export function fixtureTaskbarSlot(elements, appId) {
  if (!Array.isArray(elements)) return 0;
  const slots = [];
  const ids = new Set();
  const pending = [...elements];
  for (const element of pending) {
    if (Array.isArray(element.children)) pending.push(...element.children);
    const id = element.automationId?.toLowerCase() ?? "";
    const button = element.className?.toLowerCase().includes("tasklistbutton");
    if (id.includes("overflow") && element.isOffscreen === false) return 0;
    if (!button && !id.startsWith("appid:")) continue;
    if (
      !button ||
      !id.startsWith("appid:") ||
      ids.has(id) ||
      element.isOffscreen !== false ||
      element.isEnabled !== true ||
      !Number.isFinite(element.x) ||
      !(element.width > 0)
    )
      return 0;
    ids.add(id);
    slots.push({ id, x: element.x, end: element.x + element.width });
  }
  slots.sort((a, b) => a.x - b.x);
  if (slots.some((item, index) => index > 0 && slots[index - 1].end > item.x))
    return 0;
  const slot =
    slots.findIndex(({ id }) => id.slice(6).trim() === appId.toLowerCase()) + 1;
  return slot <= 10 ? slot : 0;
}

function operatingSystemMatches(sample, { os, events }) {
  if (!os.matched) return false;
  const hooks = [events.mouseCount, events.keyCount];
  if (!sample.hooks.every((count, i) => count === hooks[i])) return false;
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

function detected(trial, operation) {
  return [
    trial.recordsPassed,
    trial.notificationRequestPassed,
    trial.candidates === 1,
    trial.classified[operation] === 1,
  ].every(Boolean);
}

export function compareTrial(action, measurement, trial, normalBuild) {
  const sample = cases[action];
  if (!operatingSystemMatches(sample, measurement))
    return "os-evidence-mismatch";
  if (!trial.valid || trial.caseId !== sample.caseId)
    return "invalid-product-trial";
  if (normalBuild || !sample.operation)
    return excluded(trial) ? null : "unexpected-detection";
  return detected(trial, sample.operation) ? null : "detection-mismatch";
}

export function persistedCountsMatch(
  rows,
  normalBuild,
  actions = ["maximize", "close"],
) {
  const expected = new Map();
  if (!normalBuild) {
    for (const action of actions) {
      const { operation, origin } = cases[action];
      if (!operation) continue;
      const count = expected.get(operation) ?? { mouse: 0, key: 0 };
      count[origin]++;
      expected.set(operation, count);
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
