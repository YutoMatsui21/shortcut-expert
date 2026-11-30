import { randomUUID } from "node:crypto";

type PendingConfirmation = { frame: object; token: string; expires: number };

function matches(
  pending: PendingConfirmation | null,
  frame: object,
  token: string,
): pending is PendingConfirmation {
  return pending !== null && pending.frame === frame && pending.token === token;
}

// Ephemeral authority only: never persist a renderer's confirmation across navigation/restart.
export class DeleteConfirmation {
  private pending: PendingConfirmation | null = null;
  private now: () => number;
  constructor(now = () => performance.now()) {
    this.now = now;
  }
  issue(frame: object): string {
    const token = randomUUID();
    this.pending = { frame, token, expires: this.now() + 300_000 };
    return token;
  }
  consume(frame: object, token: string): void {
    const value = this.pending;
    if (!matches(value, frame, token) || this.now() >= value.expires)
      throw new Error("Invalid delete confirmation.");
    this.pending = null;
  }
  cancel(frame: object, token: string): void {
    if (matches(this.pending, frame, token)) this.pending = null;
  }
  clear(): void {
    this.pending = null;
  }
}
