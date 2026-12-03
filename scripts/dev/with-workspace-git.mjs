import { spawnSync } from "node:child_process";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const [command, ...args] = process.argv.slice(2);
if (!command) throw new Error("Usage: with-workspace-git.mjs <command> [args]");

const existingCount = process.env.GIT_CONFIG_COUNT || "0";
const count = Number(existingCount);
if (!/^\d+$/.test(existingCount) || !Number.isSafeInteger(count + 1))
  throw new Error("Invalid GIT_CONFIG_COUNT");

const root = resolve(fileURLToPath(new URL("../..", import.meta.url)));
const result = spawnSync(command, args, {
  env: {
    ...process.env,
    GIT_CONFIG_COUNT: String(count + 1),
    [`GIT_CONFIG_KEY_${count}`]: "safe.directory",
    [`GIT_CONFIG_VALUE_${count}`]: root.replaceAll("\\", "/"),
  },
  stdio: "inherit",
  windowsHide: true,
});
if (result.error) console.error(result.error.message);
process.exitCode = result.status ?? 1;
