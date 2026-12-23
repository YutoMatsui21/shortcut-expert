import { randomUUID } from "node:crypto";
import type { BrowserWindow } from "electron";
import type { ShortcutNotice, Snapshot } from "../shared/coach.ts";
import { noticeActionChannel } from "../shared/notification-ipc.ts";
import {
  createNotificationWindow,
  loadNotificationWindow,
} from "./custom-notification-window.ts";
import { notificationText } from "./notification-text.ts";
import type { NotificationResult } from "./standard-notification.ts";

type ActiveNotice = { window: BrowserWindow; timer?: NodeJS.Timeout };
type Report = (status: NotificationResult["status"]) => void;

export class CustomNotifications {
  private active?: ActiveNotice;
  private showCoach: () => void;
  private result: (value: NotificationResult) => void;

  constructor(
    showCoach: () => void,
    result: (value: NotificationResult) => void,
  ) {
    this.showCoach = showCoach;
    this.result = result;
  }

  async show(value: ShortcutNotice): Promise<boolean> {
    this.dispose();
    const id = randomUUID();
    const report: Report = (status) => this.result({ id, status });
    report("requested");
    let entry: ActiveNotice | undefined;
    try {
      const window = createNotificationWindow();
      entry = { window };
      this.active = entry;
      this.bindWindow(entry, report);
      await loadNotificationWindow(window, notificationText(value));
      if (this.active !== entry) return false;
      window.showInactive();
      entry.timer = setTimeout(() => this.close(entry), 4000);
      report("api-returned");
      return true;
    } catch {
      if (!entry || this.active === entry) report("failed");
      this.close(entry);
      return false;
    }
  }

  private bindWindow(entry: ActiveNotice, report: Report): void {
    const { window } = entry;
    const contents = window.webContents;
    window.once("show", () => report("show-event"));
    window.once("closed", () => this.close(entry));
    contents.once("render-process-gone", () => {
      if (this.active !== entry) return;
      report("failed");
      this.close(entry);
    });
    contents.ipc.on(noticeActionChannel, (event, action: unknown) => {
      if (this.active !== entry || event.senderFrame !== contents.mainFrame)
        return;
      if (action !== "open" && action !== "dismiss") return;
      this.close(entry);
      if (action === "open") this.showCoach();
    });
  }

  private close(entry: ActiveNotice | undefined): void {
    if (!entry || this.active !== entry) return;
    this.active = undefined;
    clearTimeout(entry.timer);
    if (!entry.window.isDestroyed()) entry.window.destroy();
  }

  updateObservationState({
    observing,
    notificationsPaused,
  }: Pick<Snapshot, "observing" | "notificationsPaused">): void {
    if (observing && !notificationsPaused) return;
    const active = this.active;
    if (active?.timer === undefined) this.close(active);
  }

  dispose(): void {
    this.close(this.active);
  }
}
