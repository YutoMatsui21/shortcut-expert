export const cases = {
  maximize: {
    caseId: "P03m",
    operation: "W03",
    hooks: [2, 0],
    event: "locations",
  },
  close: { caseId: "P11k", operation: "W11", hooks: [0, 4], event: "closes" },
  right: { caseId: "N01-same", operation: null, hooks: [2, 0] },
  double: { caseId: "N01-same", operation: null, hooks: [4, 0] },
};

function operatingSystemMatches(sample, { os, events }) {
  if (!os.matched || !os.automationWindow) return false;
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

export function persistedCountsMatch(rows, normalBuild) {
  if (normalBuild) return rows.length === 0;
  return (
    rows.length === 2 &&
    rows[0].operation === "W03" &&
    rows[0].mouse === 1 &&
    rows[0].key === 0 &&
    rows[1].operation === "W11" &&
    rows[1].mouse === 0 &&
    rows[1].key === 1
  );
}
