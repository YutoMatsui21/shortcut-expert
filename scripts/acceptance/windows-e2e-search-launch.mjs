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
for (const surface of surfaces.filter((value) => value !== "start-pinned"))
  for (const result of ["cold", "existing"])
    searchLaunchCodes[`${surface}-taskbar-${result}-click`] = "W12";

function shellTaskbarLaunchPassed(route, { launch, taskbar }, candidate) {
  const existing = route.endsWith("-existing-click");
  const expectedRoute = route.startsWith("start-")
    ? "start-click"
    : "search-click";
  const proof = candidate.evidence?.results?.[0];
  return (
    launch.activated === true &&
    launch.existing === existing &&
    taskbar?.pinned === true &&
    taskbar.restored === true &&
    candidate.evidence?.results?.length === 1 &&
    proof?.kind === "taskbar" &&
    proof.route === expectedRoute &&
    proof.slot === launch.slot &&
    proof.result === (existing ? "existing-window" : "new-window")
  );
}

export function searchLaunchPassed(route, proof) {
  if (proof.launch?.via !== route) return false;
  const candidates = proof.launch.candidates;
  if (!Array.isArray(candidates) || candidates.length !== 1) return false;
  const [candidate] = candidates;
  if (searchLaunchCodes[route] === "W12")
    return shellTaskbarLaunchPassed(route, proof, candidate);
  if (proof.systemTool?.opened !== true || proof.systemTool.closed !== true)
    return false;
  const expectedRoute = route.startsWith("start-")
    ? "start-click"
    : "search-click";
  return (
    candidate.evidence?.results?.some(
      (item) =>
        item.route === expectedRoute && item.kind === "standard-app-launch",
    ) === true
  );
}

export async function checkSearchRecord(config, route, report) {
  const slot = report.shell.launch.slot;
  const messages = report.shell.launch.candidates;
  delete report.shell.launch.candidates;
  report.records = await recordSearchLaunch(
    resolve(config.work, `${route}-${report.iteration}`),
    messages,
    searchLaunchCodes[route],
    slot === undefined ? null : `Win + ${slot === 10 ? 0 : slot}`,
  );
  return report.records.passed;
}

async function recordSearchLaunch(data, messages, expected, expectedShortcut) {
  await mkdir(data);
  const repository = new SqliteRepository(
    data,
    resolve("src/main/storage-worker.ts"),
  );
  const notifications = [];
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
  try {
    await coach.initialize();
    coach.begin(1);
    for (const message of messages) {
      const candidate = independentCandidate(message);
      if (candidate) await coach.accept(candidate);
    }
    const counts = (await repository.load(date)).counts[date] ?? {};
    const passed =
      Object.keys(counts).length === 1 &&
      counts[expected]?.mouse === 1 &&
      counts[expected]?.key === 0 &&
      notifications.length === 1 &&
      notifications[0].operation === expected &&
      (expectedShortcut === null ||
        notifications[0].shortcut === expectedShortcut);
    return { counts, notifications, passed };
  } finally {
    await repository.close();
  }
}
