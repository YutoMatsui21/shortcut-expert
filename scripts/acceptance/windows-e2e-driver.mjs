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
  "interactive-windows-11-required",
  "input-desktop-inaccessible",
  "unlocked-console-desktop-required",
  "input-not-neutral",
  "private-desktop-attach-unavailable",
  "private-desktop-create-unavailable",
  "private-desktop-input-unavailable",
  "private-desktop-switch-unavailable",
  "hooks-or-app-launch-unavailable",
  "target-focus-timeout",
  "target-already-maximized",
  "maximize-button-unavailable",
  "cursor-position-unavailable",
  "cursor-position-mismatch",
  "target-hit-mismatch",
  "target-region-mismatch",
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
  #switched = false;
  #restored = false;
  #releaseUnconfirmed = false;

  constructor(driver, executable, env, signal) {
    this.#signal = signal;
    this.#child = spawn(driver, ["--isolated-consented", executable], {
      stdio: ["pipe", "pipe", "ignore"],
      windowsHide: true,
      env,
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
      case "switching":
        this.#switched = true;
        return;
      case "restored":
        this.#restored = true;
        return;
      case "input-release-unconfirmed":
        this.#releaseUnconfirmed = true;
        break;
      default:
        break;
    }
    this.#messages.push(message);
  }

  async expect(expected, command) {
    const message = await this.ask(command);
    if (message.state !== expected)
      throw driverFailure(message.state, message.data);
    return message.data;
  }

  async ask(command) {
    this.#signal.throwIfAborted();
    if (command && !this.#closed) this.#child.stdin.write(command + "\n");
    return until(
      () =>
        this.#messages.shift() ?? (this.#closed && { state: "driver-exited" }),
      "driver-response-timeout",
      this.#signal,
    );
  }

  async close() {
    this.#child.stdin.end();
    const code = await this.#exit;
    const restoreUnconfirmed = this.#switched && !this.#restored;
    return {
      code,
      restored: this.#restored,
      releaseUnconfirmed: this.#releaseUnconfirmed,
      reason: restoreUnconfirmed
        ? "restore-unconfirmed"
        : this.#releaseUnconfirmed
          ? "input-release-unconfirmed"
          : undefined,
    };
  }

  ensureRunning() {
    const message = this.#messages[0];
    if (message) throw driverFailure(message.state);
    if (this.#closed) throw driverFailure("driver-exited");
  }
}
