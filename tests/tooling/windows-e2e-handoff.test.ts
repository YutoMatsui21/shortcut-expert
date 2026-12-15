import assert from "node:assert/strict";
import * as children from "node:child_process";
import { EventEmitter } from "node:events";
import { PassThrough } from "node:stream";
import { mock, test } from "node:test";

// No desktop or subprocess. Only the pipe endpoint is synthetic.
let peer: ReturnType<typeof pinDriver>;
mock.module("node:child_process", {
  namedExports: { ...children, spawn: () => peer.child },
});
const { runShell } =
  await import("../../scripts/acceptance/windows-e2e-product.mjs");
const { DesktopDriver } =
  await import("../../scripts/acceptance/windows-e2e-driver.mjs");

function pinDriver(rejected?: { interrupted: boolean }) {
  const child = Object.assign(new EventEmitter(), {
    pid: 27,
    stdin: new PassThrough(),
    stdout: new PassThrough(),
  });
  const requests: string[] = [];
  function send(state: string, data?: unknown) {
    child.stdout.write(JSON.stringify({ state, data }) + "\n");
  }
  const cleanup = {
    foregroundRestored: true,
    shellRestored: true,
    interrupted: false,
    fixtureStopped: true,
    shortcutRemoved: true,
    catalogRemoved: true,
    taskbar: {
      attempted: true,
      stopped: true,
      pinned: true,
      unpinned: true,
      restored: true,
    },
  };
  send("awaiting-activation");
  child.stdin.setEncoding("utf8").on("data", (data: string) => {
    const command = data.trim();
    requests.push(command);
    if (command === "activate-121") {
      if (rejected) {
        send("handoff", 456);
        send("cleanup", { ...cleanup, ...rejected });
        send("existing-system-window");
        return;
      }
      send("handoff", 234);
      send("pinned", { token: "test-only" });
    } else if (command === "resume-345") {
      send("handoff", 456);
      send("cleanup", cleanup);
      send("shell-passed");
    }
  });
  child.stdin.once("end", () => {
    child.stdout.end();
    child.emit("close", rejected ? 1 : 0);
  });
  return { child, requests, send };
}

type Transfer = {
  coldToken: string;
  grant(): string;
  resume(command: string): Promise<unknown>;
};

function setup(rejected?: { interrupted: boolean }) {
  peer = pinDriver(rejected);
  const returned: string[] = [];
  const config = {
    app: undefined,
    coldToken: undefined,
    driverPath: "fixture",
    selectedCases: ["taskbar-cold"],
    shellRoute: "taskbar-cold",
    standby: false,
    winapp: "fixture",
    signal: new AbortController().signal,
    grant: (pid: number) => {
      assert.equal(pid, peer.child.pid);
      return "activate-121";
    },
    resume: (command: string) => returned.push(command),
  };
  return { config, returned, report: {} };
}

void test("cold-taskbar input rights must return through both drivers", async () => {
  const { config, returned, report } = setup();
  await runShell(config, "taskbar-cold", report, async (child: Transfer) => {
    assert.equal(child.coldToken, "test-only");
    assert.equal(child.grant(), "activate-234");
    assert.throws(() => child.grant(), /input-handoff-unconfirmed/);
    await child.resume("resume-345");
  });
  assert.deepEqual(peer.requests, ["activate-121", "resume-345"]);
  assert.deepEqual(returned, ["resume-456"]);
  assert.doesNotMatch(JSON.stringify(report), /handoff|234|345|456/);
});

void test("an interrupted launch never requests a second context menu", async () => {
  const { config, returned, report } = setup();
  await assert.rejects(
    runShell(config, "taskbar-cold", report, (child: Transfer) => {
      assert.equal(child.grant(), "activate-234");
      throw new Error("input-release-unconfirmed");
    }),
    /input-release-unconfirmed/,
  );
  assert.deepEqual(peer.requests, ["activate-121"]);
  assert.deepEqual(returned, []);
});

void test("only a fresh DWORD can authorize an input handoff", async () => {
  const { config } = setup();
  const driver = new DesktopDriver(config, {});
  await driver.expect("awaiting-activation");
  for (const invalid of [null, -1, 1.5, 4294967296, "12"]) {
    peer.send("handoff", invalid);
    assert.throws(
      () => driver.handoff("activate"),
      /input-handoff-unconfirmed/,
    );
  }
  for (const stamp of [0, 4294967295]) {
    peer.send("handoff", stamp);
    assert.equal(driver.handoff("resume"), "resume-" + stamp);
  }
  await driver.close();
});

for (const interrupted of [false, true]) {
  void test(`a protected system window only returns safe control (interrupted=${interrupted})`, async () => {
    const { config, returned, report } = setup({ interrupted });
    await assert.rejects(
      runShell(config, "settings", report, undefined),
      /existing-system-window/,
    );
    assert.deepEqual(peer.requests, ["activate-121"]);
    assert.deepEqual(returned, interrupted ? [] : ["resume-456"]);
  });
}
