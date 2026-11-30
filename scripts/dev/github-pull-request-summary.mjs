import { createHash } from "node:crypto";

export function validateHead(head) {
  if (!/^[a-f0-9]{40}$/i.test(head))
    throw new Error("Expected a full --head SHA");
}

function pullRequestChecks(pr) {
  const contexts = pr.commits.nodes[0]?.commit.statusCheckRollup?.contexts;
  const checks = (contexts?.nodes ?? []).map((c) =>
    c.__typename === "CheckRun"
      ? { name: c.name, status: c.status, conclusion: c.conclusion }
      : { name: c.context, status: c.state, conclusion: c.state },
  );
  const truncated = checksTruncated(pr, contexts);
  // This repository's Quality job is required even when unrelated bot checks finish first.
  const requiredChecks = ["windows-quality"];
  const requiredChecksPassed = requiredChecks.every((name) =>
    checks.some(
      (check) => check.name === name && checkPassed(check, ["SUCCESS"]),
    ),
  );
  return {
    checks,
    truncated,
    requiredChecks,
    checksPassed:
      !truncated &&
      requiredChecksPassed &&
      checks.every((check) =>
        checkPassed(check, ["SUCCESS", "NEUTRAL", "SKIPPED"]),
      ),
  };
}

function checksTruncated(pr, contexts) {
  return (
    !!contexts?.pageInfo.hasNextPage ||
    !!pr.reviews.pageInfo.hasPreviousPage ||
    !!pr.reviewThreads.pageInfo.hasNextPage ||
    pr.reviewThreads.nodes.some(
      (thread) => thread.comments.pageInfo.hasNextPage,
    )
  );
}

function checkPassed(check, conclusions) {
  return (
    check.status === "SUCCESS" ||
    (check.status === "COMPLETED" && conclusions.includes(check.conclusion))
  );
}

export function summarizePullRequest(pr, expectedHead) {
  validateHead(expectedHead);
  if (!pr || pr.headRefOid !== expectedHead)
    throw new Error("PR head changed; inspect the new head before checking it");
  return {
    head: expectedHead,
    state: pr.state,
    mergeable: pr.mergeable,
    ...pullRequestChecks(pr),
    reviews: pr.reviews.nodes.map((r) => ({
      id: r.databaseId,
      author: r.author?.login,
      state: r.state,
      head: r.commit?.oid,
    })),
    comments: pr.comments.nodes.map((c) => ({
      id: c.databaseId,
      author: c.author?.login,
      createdAt: c.createdAt,
    })),
    feedbackRevision: createHash("sha256")
      .update(JSON.stringify([pr.reviews, pr.comments, pr.reviewThreads]))
      .digest("hex"),
    earlierCommentsOmitted: pr.comments.pageInfo.hasPreviousPage,
    unresolvedThreads: pr.reviewThreads.nodes.filter((t) => !t.isResolved)
      .length,
    reviewDecision:
      "Inspect Codex feedback for this head; comment IDs and zero threads alone do not certify review completion.",
  };
}
