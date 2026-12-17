import { spawn } from "node:child_process";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";

export class ValidationFailure extends Error {
  constructor(reason, status = "failed", windowsError) {
    super(reason);
    this.status = status;
    this.windowsError = windowsError;
  }
}

const unavailable = new Set([
  "windows-11-required",
  "local-interactive-session-required",
  "input-desktop-unavailable",
  "default-input-desktop-required",
  "thread-desktop-unavailable",
  "default-thread-desktop-required",
  "foreground-window-unavailable",
  "preexisting-shell-surface",
  "input-not-neutral",
  "input-media-key-not-neutral",
  "input-not-neutral-or-interrupted",
  "hooks-or-app-launch-unavailable",
  "existing-system-window",
  "system-query-unavailable",
  "task-manager-elevation-boundary",
  "browser-fixture-unavailable",
  "target-focus-timeout",
  "maximize-button-unavailable",
  "target-hit-mismatch",
]);

export function driverFailure(state, windowsError) {
  return new ValidationFailure(
    state,
    unavailable.has(state) ? "unavailable" : "failed",
    Number.isInteger(windowsError) ? windowsError : undefined,
  );
}

export async function until(read, reason, signal, timeout = 7000) {
  const deadline = performance.now() + timeout;
  while (!signal.aborted && performance.now() < deadline) {
    const value = await read();
    if (value) return value;
    await delay(60, undefined, { signal });
  }
  throw driverFailure(signal.aborted ? "interrupted" : reason);
}

export class DesktopDriver {
  #child;
  #messages = [];
  #exit;
  #closed = false;
  #signal;
  #cleanup;
  #idle;
  #releaseUnconfirmed = false;
  constructor(
    {
      driverPath,
      app,
      winapp,
      signal,
      shellRoute,
      coldToken,
      standby,
      selectedCases,
    },
    env,
  ) {
    this.#signal = signal;
    const args = standby
      ? ["--standby-consented", winapp]
      : shellRoute
        ? ["--shell-consented", shellRoute, winapp]
        : ["--run-consented", app, winapp];
    if (selectedCases?.length === 1 && selectedCases[0].startsWith("chrome-"))
      args.push("--chrome", selectedCases[0]);
    if (coldToken) args.push("--taskbar-cold", coldToken);
    this.#child = spawn(driverPath, args, {
      stdio: ["pipe", "pipe", "ignore"],
      windowsHide: true,
      env: { ...env, WINAPP_CLI_TELEMETRY_OPTOUT: "1" },
    });
    this.#child.stdin.on("error", () => {});
    this.#child.on("error", () =>
      this.#messages.push({ state: "driver-launch-failed" }),
    );
    this.#exit = new Promise((resolve) =>
      this.#child.once("close", (code) => {
        this.#closed = true;
        resolve(code);
      }),
    );
    createInterface({ input: this.#child.stdout }).on("line", (text) => {
      try {
        const message = JSON.parse(text);
        this.#receive(message);
      } catch {
        this.#messages.push({ state: "driver-protocol" });
      }
    });
  }

  #receive(message) {
    switch (message.state) {
      case "handoff":
        // Only relay the current session's idle check to its peer. Never
        // include a last-input value in errors, cleanup, or a report.
        this.#idle = message.data;
        return;
      case "cleanup":
        this.#cleanup = message.data;
        return;
      case "input-release-unconfirmed":
        this.#releaseUnconfirmed = true;
        break;
      default:
        break;
    }
    this.#messages.push(message);
  }

  handoff(verb) {
    const value = this.#idle;
    this.#idle = undefined;
    // GetLastInputInfo returns a DWORD, including zero after wraparound.
    if (value >>> 0 !== value)
      throw new ValidationFailure("input-handoff-unconfirmed");
    return `${verb}-${value}`;
  }

  async expect(expected, command, timeout) {
    const message = await this.ask(command, timeout);
    if (message.state !== expected)
      throw driverFailure(message.state, message.data);
    return message.data;
  }

  async ask(command, timeout) {
    this.#signal.throwIfAborted();
    if (command && !this.#closed) this.#child.stdin.write(command + "\n");
    return until(
      () =>
        this.#messages.shift() ?? (this.#closed && { state: "driver-exited" }),
      "driver-response-timeout",
      this.#signal,
      timeout,
    );
  }

  async close(timeout = 7000) {
    this.#child.stdin.end();
    const code = await this.#awaitExit(timeout);
    if (code === undefined) {
      this.#child.kill();
      await this.#awaitExit(3000);
      return { releaseUnconfirmed: true, reason: "driver-shutdown-timeout" };
    }
    return {
      code,
      ...this.#cleanup,
      releaseUnconfirmed: this.#releaseUnconfirmed,
      reason: this.#releaseUnconfirmed
        ? "input-release-unconfirmed"
        : undefined,
    };
  }

  async #awaitExit(timeout) {
    const cancel = new AbortController();
    try {
      return await Promise.race([
        this.#exit,
        delay(timeout, undefined, { signal: cancel.signal }),
      ]);
    } finally {
      cancel.abort();
    }
  }

  get pid() {
    return this.#child.pid;
  }

  ensureRunning() {
    const message = this.#messages[0];
    if (message) throw driverFailure(message.state);
    if (this.#closed) throw driverFailure("driver-exited");
  }
}
