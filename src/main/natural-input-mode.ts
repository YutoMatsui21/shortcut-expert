export function retiredNaturalInput(argv: readonly string[]): boolean {
  return argv.includes("--w08-natural-acceptance");
}

// Both bootstrap isolation and ARM gating must recognize exactly the same flags.
export function naturalInputOperation(
  argv: readonly string[],
): "W01" | "W12" | "ALL" | null {
  if (retiredNaturalInput(argv))
    throw new Error("UNSUPPORTED_NATURAL_OPERATION");
  if (argv.includes("--final-natural-acceptance")) return "ALL";
  if (argv.includes("--w01-natural-acceptance")) return "W01";
  if (argv.includes("--w12-natural-acceptance")) return "W12";
  return null;
}
