import type { Writable } from "node:stream";

const responseTypes: Record<string, string> = {
  start: "started",
  stop: "stopped",
  shutdown: "stopped",
  fixtureCandidate: "injected",
  fixtureFocus: "focus",
};

export function isHelperRequestTimeout(error: unknown): boolean {
  return error instanceof Error && error.message === "helper-request-timeout";
}

export class ObserverRequests {
  private requestId = 0;
  private pending = new Map<
    number,
    {
      type: string;
      resolve(value: Record<string, unknown>): void;
      reject(error: Error): void;
      timer: NodeJS.Timeout;
    }
  >();

  send(
    output: Writable,
    command: string,
    extra: Record<string, unknown>,
  ): Promise<Record<string, unknown>> {
    const requestId = ++this.requestId;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(requestId);
        reject(new Error("helper-request-timeout"));
      }, 2500);
      this.pending.set(requestId, {
        type: responseTypes[command],
        resolve,
        reject,
        timer,
      });
      output.write(
        JSON.stringify({ command, requestId, ...extra }) + "\n",
        (error) => {
          if (error) {
            clearTimeout(timer);
            this.pending.delete(requestId);
            reject(error);
          }
        },
      );
    });
  }

  settle(message: Record<string, unknown>): void {
    const { requestId } = message;
    if (typeof requestId !== "number") return;
    const pending = this.pending.get(requestId);
    if (!pending) return;
    if (message.type !== "fault" && message.type !== pending.type)
      throw new Error("response-type");
    clearTimeout(pending.timer);
    this.pending.delete(requestId);
    if (message.type === "fault") pending.reject(new Error("helper-fault"));
    else pending.resolve(message);
  }

  rejectAll(): void {
    for (const entry of this.pending.values()) {
      clearTimeout(entry.timer);
      entry.reject(new Error("helper-failed"));
    }
    this.pending.clear();
  }
}
