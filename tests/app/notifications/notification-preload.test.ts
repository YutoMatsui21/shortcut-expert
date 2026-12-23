import assert from "node:assert/strict";
import { test } from "node:test";
import { noticeActionChannel } from "../../../src/shared/notification-ipc.ts";

class NoticeElement extends EventTarget {
  textContent: string | null = null;
}

void test("sets literal notification text and sends separate open and dismiss actions", async (t) => {
  const title = new NoticeElement();
  const body = new NoticeElement();
  const open = new NoticeElement();
  const dismiss = new NoticeElement();
  const elements = new Map([
    ["notice-title", title],
    ["notice-body", body],
    ["notice-open", open],
    ["notice-dismiss", dismiss],
  ]);
  const dom = new EventTarget();
  const text = { title: "Win + ↑", body: "<b>操作名</b>\n別の操作" };
  const send = t.mock.fn<(channel: string, action: string) => void>();

  Object.assign(globalThis, {
    window: dom,
    document: { getElementById: (id: string) => elements.get(id) },
    location: { search: new URLSearchParams(text).toString() },
  });
  t.mock.module("electron", {
    namedExports: { ipcRenderer: { send } },
  });
  await import("../../../src/preload/notification.ts");
  dom.dispatchEvent(new Event("DOMContentLoaded"));
  assert.equal(title.textContent, text.title);
  assert.equal(body.textContent, text.body);
  dismiss.dispatchEvent(new Event("click"));
  open.dispatchEvent(new Event("click"));
  assert.deepEqual(
    send.mock.calls.map((call) => call.arguments),
    [
      [noticeActionChannel, "dismiss"],
      [noticeActionChannel, "open"],
    ],
  );
});
