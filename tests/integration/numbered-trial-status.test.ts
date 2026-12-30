import assert from "node:assert/strict";
import { mkdtemp, readFile, rename, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { setTimeout as delay } from "node:timers/promises";
import { windowDiagnosticKeys } from "../../src/shared/window-diagnostics.ts";
import { runTrialControl } from "../../src/validation/acceptance/trial-control.ts";
import { deferred } from "../support/fixtures.ts";

async function acknowledgment(directory: string, sequence: number) {
  const file = join(directory, `status-${sequence}.json`);
  for (let attempt = 0; attempt < 100; attempt++) {
    try {
      return JSON.parse(await readFile(file, "utf8"));
    } catch (error) {
      if ((error as NodeJS.ErrnoException).code !== "ENOENT") throw error;
      await delay(25);
    }
  }
  throw new Error("Missing numbered acknowledgment");
}

void test(
  "automated trial acknowledgments retain prior responses and finish once on end",
  { timeout: 5000 },
  async () => {
    const dir = await mkdtemp(join(tmpdir(), "coach-numbered-trial-"));
    let armed = false;
    const quit = deferred<void>();
    const control = runTrialControl(
      dir,
      { start: async () => {}, stop: async () => {} },
      async () => quit.resolve(),
      "AUTOMATION",
      () => ({
        get armed() {
          return armed;
        },
        results: [],
        candidate() {},
        observe() {},
        expire() {},
        async arm() {
          armed = true;
        },
        async finish() {
          armed = false;
        },
        noticeRequested() {},
      }),
      { numberedStatus: true },
    );
    const send = async (sequence: number, action: string) => {
      const file = join(dir, "request.tmp");
      await writeFile(file, JSON.stringify({ sequence, action }));
      await rename(file, join(dir, `control-${sequence}.json`));
      return acknowledgment(dir, sequence);
    };
    try {
      const ready = await acknowledgment(dir, 0);
      assert.equal(ready.state, "IDLE");
      assert.deepEqual(ready.diagnosticKeys, [...windowDiagnosticKeys]);
      assert.equal((await send(1, "arm")).state, "ARMED");
      await writeFile(join(dir, "control-2.json"), "{");
      assert.equal((await acknowledgment(dir, 2)).error, true);
      assert.equal((await acknowledgment(dir, 1)).state, "ARMED");
      assert.equal((await send(3, "arm")).state, "ARMED");
      assert.equal((await send(4, "end")).state, "CLOSED");
      await quit.promise;
    } finally {
      control.dispose();
      await rm(dir, { recursive: true, force: true });
    }
  },
);
