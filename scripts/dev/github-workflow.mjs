import { spawnSync } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import {
  mkdirSync,
  existsSync,
  readFileSync,
  writeFileSync,
  renameSync,
  unlinkSync,
} from "node:fs";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { withCleanup } from "./cleanup.mjs";
import { issueSection } from "./github-issue-section.mjs";

import {
  summarizePullRequest,
  validateHead,
} from "./github-pull-request-summary.mjs";

export { summarizePullRequest } from "./github-pull-request-summary.mjs";
export { issueSection } from "./github-issue-section.mjs";

function validateTarget(repo, number) {
  if (!/^[\w.-]+\/[\w.-]+$/.test(repo) || !positiveNumber(number))
    throw new Error(
      "Expected --repo=owner/name and a positive issue/PR number",
    );
}
function positiveNumber(number) {
  return Number.isSafeInteger(number) && number >= 1;
}
function hash(body) {
  return createHash("sha256").update(body).digest("hex");
}
function readJson(file) {
  return JSON.parse(readFileSync(file, "utf8"));
}
function writeJson(file, data) {
  const temporary = file + "." + randomUUID() + ".tmp";
  withCleanup(
    () => {
      writeFileSync(temporary, JSON.stringify(data) + "\n", "utf8");
      renameSync(temporary, file);
    },
    () => {
      try {
        unlinkSync(temporary);
      } catch (error) {
        if (error.code !== "ENOENT") throw error;
      }
    },
  );
}
export function githubJson(args) {
  const result = spawnSync("gh", args, {
    encoding: "utf8",
    windowsHide: true,
    maxBuffer: 16 * 1024 * 1024,
    timeout: 60_000,
  });
  if (result.error || result.status !== 0)
    throw new Error(
      "GitHub read failed; check this environment's gh authentication/permissions before retrying. " +
        (result.error?.message ?? result.stderr.trim()).slice(0, 500),
    );
  return JSON.parse(result.stdout);
}

export function cacheIssue({
  root,
  repo,
  number,
  refresh = false,
  fetchJson = githubJson,
}) {
  validateTarget(repo, number);
  const directory = join(root, ".tools/issues", repo.replace("/", "--"));
  mkdirSync(directory, { recursive: true });
  const file = join(directory, `${number}.json`);
  if (existsSync(file) && !refresh) {
    const cached = readJson(file);
    if (!validIssueCache(cached, repo, number))
      throw new Error(
        "Issue cache is invalid; use --refresh to fetch a verified replacement",
      );
    return { ...cached, cached: true };
  }
  const issue = fetchJson(["api", `repos/${repo}/issues/${number}`]);
  if (!validIssueResponse(issue, repo, number))
    throw new Error(
      "Issue response identity/body/revision is invalid; cache was not replaced",
    );
  const cached = {
    repo,
    number,
    url: issue.html_url,
    updatedAt: issue.updated_at,
    sha256: hash(issue.body),
    body: issue.body,
  };
  writeJson(file, cached);
  return { ...cached, cached: false };
}

function issueUrl(repo, number) {
  return `https://github.com/${repo}/issues/${number}`;
}

function validIssueCache(cached, repo, number) {
  return (
    cached.repo === repo &&
    cached.number === number &&
    cached.url === issueUrl(repo, number) &&
    typeof cached.updatedAt === "string" &&
    typeof cached.body === "string" &&
    cached.sha256 === hash(cached.body)
  );
}

function validIssueResponse(issue, repo, number) {
  return (
    issue.number === number &&
    issue.html_url === issueUrl(repo, number) &&
    typeof issue.body === "string" &&
    typeof issue.updated_at === "string"
  );
}

const prQuery = `query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){pullRequest(number:$number){
  headRefOid state mergeable
  commits(last:1){nodes{commit{statusCheckRollup{contexts(first:100){pageInfo{hasNextPage} nodes{
    __typename ... on CheckRun{name status conclusion detailsUrl} ... on StatusContext{context state targetUrl}
  }}}}}}
  reviews(last:100){pageInfo{hasPreviousPage} nodes{databaseId author{login} state body commit{oid}}}
  comments(last:20){pageInfo{hasPreviousPage} nodes{databaseId author{login} body createdAt updatedAt}}
  reviewThreads(first:100){pageInfo{hasNextPage} nodes{isResolved isOutdated comments(first:100){pageInfo{hasNextPage} nodes{path body author{login}}}}}
}}}`;

function fetchPullRequest(repo, number, fetchJson) {
  const [owner, name] = repo.split("/");
  const data = fetchJson([
    "api",
    "graphql",
    "-f",
    `query=${prQuery}`,
    "-f",
    `owner=${owner}`,
    "-f",
    `name=${name}`,
    "-F",
    `number=${number}`,
  ]);
  if (data.errors?.length)
    throw new Error("GitHub GraphQL response has errors; no status accepted");
  return data.data?.repository?.pullRequest;
}

function cachePullRequestStatus(root, repo, number, summary) {
  const directory = join(root, ".tools/pr-status", repo.replace("/", "--"));
  mkdirSync(directory, { recursive: true });
  const file = join(directory, `${number}.json`);
  const digest = hash(JSON.stringify(summary));
  const previous = existsSync(file) ? readJson(file) : null;
  const changed = previous?.digest !== digest;
  writeJson(file, { digest, head: summary.head });
  return changed;
}

function compactStatus(summary) {
  const {
    head,
    checksPassed,
    requiredChecks,
    unresolvedThreads,
    truncated,
    earlierCommentsOmitted,
  } = summary;
  return {
    head,
    checksPassed,
    requiredChecks,
    unresolvedThreads,
    truncated,
    earlierCommentsOmitted,
  };
}

export function pullRequestStatus({
  root,
  repo,
  number,
  head,
  details = false,
  fetchJson = githubJson,
}) {
  validateTarget(repo, number);
  validateHead(head);
  const pr = fetchPullRequest(repo, number, fetchJson);
  const summary = summarizePullRequest(pr, head);
  const changed = cachePullRequestStatus(root, repo, number, summary);
  return {
    changed,
    ...(changed || details ? summary : compactStatus(summary)),
    ...(details
      ? {
          feedback: {
            reviews: pr.reviews,
            comments: pr.comments,
            threads: pr.reviewThreads,
          },
        }
      : {}),
  };
}

function readOptions(options) {
  const values = {};
  for (const option of options) {
    const match = /^--(repo|head|section)=(.+)$/.exec(option);
    const key =
      match?.[1] ??
      (["--refresh", "--details"].includes(option) ? option.slice(2) : null);
    if (!key || Object.hasOwn(values, key))
      throw new Error("Unknown or repeated option");
    values[key] = match ? match[2] : true;
  }
  return values;
}

function printIssue(root, repo, number, values) {
  if (values.head || values.details)
    throw new Error("Issue options: --repo, --refresh, --section");
  const { body, ...metadata } = cacheIssue({
    root,
    repo,
    number,
    refresh: values.refresh,
  });
  console.log(JSON.stringify(metadata));
  console.log(issueSection(body, values.section));
}

function printPullRequestStatus(root, repo, number, values) {
  if (values.section || values.refresh)
    throw new Error("PR options: --repo, --head, --details");
  const result = pullRequestStatus({
    root,
    repo,
    number,
    head: values.head,
    details: values.details,
  });
  console.log(JSON.stringify(result));
  if (result.truncated) process.exitCode = 1;
}

export function main(args) {
  const [command, rawNumber, ...options] = args;
  const values = readOptions(options);
  if (
    !["issue", "pr-status"].includes(command) ||
    !/^\d+$/.test(rawNumber ?? "")
  )
    throw new Error("Expected issue NUMBER or pr-status NUMBER");
  const number = Number(rawNumber),
    repo = values.repo ?? "";
  const root = resolve(".");
  if (command === "issue") printIssue(root, repo, number, values);
  else printPullRequestStatus(root, repo, number, values);
}
if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(resolve(process.argv[1])).href
) {
  try {
    main(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
