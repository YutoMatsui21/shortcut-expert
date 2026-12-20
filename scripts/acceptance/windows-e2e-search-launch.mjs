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
searchLaunchCodes["search-app-click"] = "W18";
searchLaunchCodes["start-app-click"] = "W18";

export function searchLaunchPassed(route, proof) {
  if (proof.launch?.via !== route) return false;
  const generic = searchLaunchCodes[route] === "W18";
  const activated = generic
    ? fixtureLaunchPassed(proof)
    : proof.systemTool?.opened === true && proof.systemTool.closed === true;
  return (
    activated && singleLaunchProof(proof.launch.candidates, route, generic)
  );
}

function fixtureLaunchPassed(proof) {
  const outcome = proof.launch.outcome;
  const required = [
    outcome?.newProcess,
    outcome?.foreground,
    proof.fixtureStopped,
    proof.shortcutRemoved,
    proof.catalogRemoved,
  ];
  return required.every((flag) => flag === true);
}

function singleLaunchProof(candidates, route, generic) {
  if (!Array.isArray(candidates) || candidates.length !== 1) return false;
  const [candidate] = candidates;
  const expectedRoute = route.startsWith("start-")
    ? "start-click"
    : "search-click";
  return (
    candidate.evidence?.results?.some(
      (item) =>
        item.route === expectedRoute &&
        item.kind === (generic ? "app-launch" : "standard-app-launch"),
    ) === true
  );
}

export async function checkSearchRecord(config, route, report) {
  const messages = report.shell.launch.candidates;
  delete report.shell.launch.candidates;
  report.records = await recordSearchLaunch(
    resolve(config.work, `${route}-${report.iteration}`),
    messages,
    searchLaunchCodes[route],
  );
  return report.records.passed;
}

async function recordSearchLaunch(data, messages, expected) {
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
    notify: async ({ operation }) => {
      notifications.push(operation);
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
      notificationsMatch(notifications, expected);
    return { counts, notifications, passed };
  } finally {
    await repository.close();
  }
}

function notificationsMatch(notifications, expected) {
  if (expected === "W18") return notifications.length === 0;
  return notifications.length === 1 && notifications[0] === expected;
}
