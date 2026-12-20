import type {
  CandidateV2,
  IndependentProof,
  IndependentResultsEvidence,
} from "../shared/coach.ts";
import { validDate } from "./dates.ts";
import { proof } from "./independent-operation-proof.ts";
import {
  confirmed,
  integer,
  keys,
  object,
  oneOf,
  type ObjectValue,
  type Origin,
} from "./independent-proof-fields.ts";

// Categories keep transport normalization independent of product operation IDs.
const simpleCategories = {
  switch: 0,
  "monitor-move": 1,
  close: 6,
  taskbar: 7,
  "standard-app-launch": 8,
  "app-launch": 8,
} as const;
function category(value: IndependentProof): number {
  if (value.kind === "state") return value.action === "maximize" ? 2 : 3;
  if (value.kind === "placement") return value.shape.endsWith("half") ? 4 : 5;
  return simpleCategories[value.kind];
}
function canonical(value: unknown): string {
  if (!object(value)) return JSON.stringify(value);
  return (
    "{" +
    Object.keys(value)
      .sort()
      .map((key) => JSON.stringify(key) + ":" + canonical(value[key]))
      .join(",") +
    "}"
  );
}
function normalizeProofs(
  values: unknown[],
  origin: Origin,
): IndependentProof[] | null {
  const results = new Map<number, IndependentProof>();
  for (const result of values) {
    if (!proof(result, origin)) return null;
    const key = category(result),
      previous = results.get(key);
    if (previous && canonical(previous) !== canonical(result)) return null;
    results.set(key, result);
  }
  if (
    results.has(simpleCategories["standard-app-launch"]) &&
    results.size !== 1
  )
    return null;
  return [...results.entries()]
    .sort(([a], [b]) => a - b)
    .map(([, result]) => result);
}
function hasCandidateIds(value: ObjectValue): boolean {
  return [value.generation, value.sequence, value.transaction].every((id) =>
    integer(id, 0x7fffffff, 1),
  );
}
function hasCandidateDate(value: unknown): boolean {
  return typeof value === "string" && validDate(value);
}
function candidateIdentity(value: ObjectValue): boolean {
  return (
    value.type === "candidate" &&
    value.protocolVersion === 2 &&
    hasCandidateIds(value) &&
    hasCandidateDate(value.date)
  );
}
function candidateInput(value: ObjectValue): boolean {
  return (
    oneOf(value.origin, "mouse key") &&
    value.route === "independent-results" &&
    value.injected === false &&
    value.conflicted === false
  );
}
function candidateHeader(value: ObjectValue): value is Omit<
  CandidateV2,
  "evidence" | "origin"
> & {
  origin: Origin;
  evidence: unknown;
} {
  return (
    keys(
      value,
      "type protocolVersion generation sequence transaction date origin route injected conflicted evidence",
    ) &&
    candidateIdentity(value) &&
    candidateInput(value)
  );
}
function hasProofs(value: unknown): boolean {
  return Array.isArray(value) && value.length > 0;
}
function completedEvidence(value: unknown): value is Omit<
  IndependentResultsEvidence,
  "results"
> & {
  results: unknown[];
} {
  if (!object(value)) return false;
  return (
    keys(value, "kind profile targetMatched released final results") &&
    value.kind === "independent-results" &&
    value.profile === "independent-results-v1" &&
    confirmed(value, "targetMatched released final") &&
    hasProofs(value.results)
  );
}
export function independentCandidate(
  value: ObjectValue,
): (CandidateV2 & { origin: Origin }) | null {
  if (!candidateHeader(value) || !completedEvidence(value.evidence))
    return null;
  const results = normalizeProofs(value.evidence.results, value.origin);
  if (!results) return null;
  return {
    type: "candidate",
    protocolVersion: 2,
    generation: value.generation,
    sequence: value.sequence,
    transaction: value.transaction,
    date: value.date,
    origin: value.origin,
    route: "independent-results",
    injected: false,
    conflicted: false,
    evidence: {
      kind: "independent-results",
      profile: "independent-results-v1",
      targetMatched: true,
      released: true,
      final: true,
      results,
    },
  };
}

export function usesIndependentResults(value: ObjectValue): boolean {
  if (value.route === "independent-results") return true;
  if (!object(value.evidence)) return false;
  return (
    value.evidence.kind === "independent-results" ||
    value.evidence.profile === "independent-results-v1"
  );
}
