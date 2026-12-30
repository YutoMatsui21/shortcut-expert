import { mkdir } from "node:fs/promises";
import { resolve } from "node:path";
import { DurableCoach } from "../../src/core/durable-coach.ts";
import { independentCandidate } from "../../src/core/independent-results.ts";
import { SqliteRepository } from "../../src/main/sqlite-repository.ts";

const standardApps = {
  explorer: "W15",
  settings: "W16",
  "task-manager": "W17",
};
const surfaces = [
  "search",
  "search-recent",
  "search-top",
  "start-pinned",
  "start-all",
];
export const searchLaunchCodes = Object.fromEntries(
  surfaces.flatMap((surface) =>
    Object.entries(standardApps).map(([app, code]) => [
      `${surface}-${app}-click`,
      code,
    ]),
  ),
);
for (const surface of surfaces)
  for (const result of ["cold", "existing", "additional"])
    searchLaunchCodes[`${surface}-taskbar-${result}-click`] =
      result === "additional" ? "W18" : "W12";

searchLaunchCodes["shift-key-taskbar-additional-click"] = "W18";
searchLaunchCodes["shift-mouse-taskbar-additional-click"] = "W18";
function shellTaskbarLaunchPassed(route, { launch, taskbar }, results) {
  const existing = route.endsWith("-existing-click");
  const [proof] = results;
  return (
    launch.activated === true &&
    launch.existing === existing &&
    taskbar?.pinned === true &&
    taskbar.restored === true &&
    (!route.startsWith("start-pinned-") || launch.startPinRestored === true) &&
    results.length === 1 &&
    matchingTaskbarResult(
      proof,
      launch.slot,
      shellProofRoute(route),
      expectedResult(route),
    )
  );
}

function expectedResult(route) {
  if (route.endsWith("-additional-click")) return "additional-window";
  return route.endsWith("-existing-click") ? "existing-window" : "new-window";
}
function matchingTaskbarResult(proof, slot, route, expected) {
  return (
    proof.kind === "taskbar" &&
    proof.route === route &&
    proof.slot === slot &&
    proof.result === (route === "win-shift-digit" ? undefined : expected)
  );
}

function shellProofRoute(route) {
  if (route.startsWith("shift-key-")) return "win-shift-digit";
  if (route.startsWith("shift-mouse-")) return "taskbar-shift-click";
  return route.startsWith("start-") ? "start-click" : "search-click";
}

export function searchLaunchPassed(route, proof) {
  if (proof.launch?.via !== route) return false;
  const candidates = proof.launch.candidates;
  if (!Array.isArray(candidates) || candidates.length !== 1) return false;
  const results = candidates[0].evidence?.results ?? [];
  if (["W12", "W18"].includes(searchLaunchCodes[route]))
    return shellTaskbarLaunchPassed(route, proof, results);
  if (proof.systemTool?.opened !== true || proof.systemTool.closed !== true)
    return false;
  return results.some(
    (item) =>
      item.route === shellProofRoute(route) &&
      item.kind === "standard-app-launch",
  );
}

export async function checkSearchRecord(config, route, report) {
  const slot = report.shell.launch.slot;
  const messages = report.shell.launch.candidates;
  delete report.shell.launch.candidates;
  report.records = await recordSearchLaunch(
    resolve(config.work, `${route}-${report.iteration}`),
    messages,
    route,
    slot === undefined
      ? null
      : `Win + ${searchLaunchCodes[route] === "W18" ? "Shift + " : ""}${slot === 10 ? 0 : slot}`,
  );
  return report.records.passed;
}

async function recordSearchLaunch(data, messages, route, expectedShortcut) {
  const expected = searchLaunchCodes[route];
  await mkdir(data);
  const repository = new SqliteRepository(
    data,
    resolve("src/main/storage-worker.ts"),
  );
  const notifications = [];
  const { coach, date } = createCoach(repository, notifications);

  try {
    await coach.initialize();
    coach.begin(1);
    for (const message of messages) {
      const candidate = independentCandidate(message);
      if (candidate) await coach.accept(candidate);
    }
    const counts = (await repository.load(date)).counts[date] ?? {};
    const passed = route.startsWith("shift-key-")
      ? soleKeyRecord(counts, notifications)
      : soleShellRecord(counts, expected) &&
        soleShellNotice(notifications, expected, expectedShortcut);
    return { counts, notifications, passed };
  } finally {
    await repository.close();
  }
}

function soleKeyRecord(counts, notifications) {
  return (
    Object.keys(counts).length === 1 &&
    counts.W18?.mouse === 0 &&
    counts.W18?.key === 1 &&
    notifications.length === 0
  );
}
function soleShellRecord(counts, expected) {
  return (
    Object.keys(counts).length === 1 &&
    counts[expected]?.mouse === 1 &&
    counts[expected]?.key === 0
  );
}

function soleShellNotice(notifications, expected, shortcut) {
  return (
    notifications.length === 1 &&
    notifications[0].operation === expected &&
    (shortcut === null || notifications[0].shortcut === shortcut)
  );
}

function createCoach(repository, notifications) {
  const date = new Intl.DateTimeFormat("sv-SE").format(new Date());
  const coach = new DurableCoach({
    repository,
    session: repository.session,
    date: () => date,
    now: () => performance.now(),
    capabilities: () => [],
    changed: () => {},
    notify: async ({ operation, shortcut }) => {
      notifications.push({ operation, shortcut });
      return true;
    },
  });
  return { coach, date };
}
