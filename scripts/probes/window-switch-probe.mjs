// Issue #7 research. Self-test does not install hooks; live mode needs explicit consent.
import { execFile, spawn } from "node:child_process";
import { createHash } from "node:crypto";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";

const root = fileURLToPath(new URL("../../", import.meta.url));
const mode = process.argv[2] ?? "--self-test";
if (
  process.platform !== "win32" ||
  process.argv.length > 3 ||
  !["--self-test", "--observe-consented"].includes(mode)
) {
  throw new Error(
    "Use --self-test or --observe-consented (explicit consent required).",
  );
}
const run = promisify(execFile);
const output = path.join(root, ".tools/validation/window-switch");
await mkdir(output, { recursive: true });
// Compile and hash the same snapshot so it includes every partial declaration.
const probeSources = ["WindowSwitchProbe.cs", "WindowSwitchProbe.Fixtures.cs"];
const bytes = Buffer.concat(
  await Promise.all(
    probeSources.map((name) =>
      readFile(path.join(root, "validation/probes", name)),
    ),
  ),
);
const sha = (value) => createHash("sha256").update(value).digest("hex");
const sourceSha256 = sha(bytes);
const snapshot = path.join(output, `source-${sourceSha256}.cs`);
const probe = path.join(output, `WindowSwitchProbe-${sourceSha256}.exe`);
await writeFile(snapshot, bytes);
const compiler = path.join(
  process.env.SystemRoot ?? "C:\\Windows",
  "Microsoft.NET/Framework64/v4.0.30319/csc.exe",
);
try {
  await run(
    compiler,
    [
      "/nologo",
      "/target:exe",
      "/platform:x64",
      `/out:${probe}`,
      "/reference:System.Web.Extensions.dll",
      "/reference:System.Windows.Forms.dll",
      "/reference:System.Drawing.dll",
      snapshot,
    ],
    { windowsHide: true, timeout: 30_000 },
  );
} catch (error) {
  console.error(error.stdout);
  throw error;
}
const { stdout } = await run(probe, ["--self-test"], {
  windowsHide: true,
  timeout: 5_000,
});
if (!stdout.includes("WINDOW_SWITCH_SELF_TEST_OK"))
  throw new Error("Fixture self-test failed");
console.log(stdout.trim());
console.log(
  JSON.stringify({
    sourceSha256,
    probeSha256: sha(await readFile(probe)),
    mode,
  }),
);
if (mode === "--observe-consented") {
  const file = path.join(output, `trials-${Date.now()}.jsonl`);
  await writeFile(
    file,
    JSON.stringify({
      kind: "session",
      sourceSha256,
      probeSha256: sha(await readFile(probe)),
      consentRequired: true,
      trialLimitSeconds: 20,
      sessionLimitSeconds: 1200,
      scope: "owned-three-window-research",
      productChanged: false,
    }) + "\n",
    { flag: "wx" },
  );
  console.log(
    JSON.stringify({
      file,
      instructions:
        "Select case; ARM; click A/B/C within 4 seconds; perform one manual case after countdown; FINISH.",
    }),
  );
  const child = spawn(probe, [mode, file], {
    windowsHide: false,
    stdio: ["ignore", "pipe", "pipe"],
  });
  child.stdout.pipe(process.stdout);
  child.stderr.pipe(process.stderr);
  const timer = setTimeout(() => child.kill(), 1_210_000);
  try {
    await new Promise((resolve, reject) => {
      child.once("error", reject);
      child.once("exit", (code, signal) =>
        code === 0
          ? resolve()
          : reject(
              new Error(
                `Incomplete session: ${code}/${signal}; unfinished trial is not evidence`,
              ),
            ),
      );
    });
  } finally {
    clearTimeout(timer);
  }
}
