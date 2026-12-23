import { ipcRenderer } from "electron";
import { noticeActionChannel } from "../shared/notification-ipc.ts";

window.addEventListener("DOMContentLoaded", () => {
  const text = new URLSearchParams(location.search);
  document.getElementById("notice-title")!.textContent = text.get("title");
  document.getElementById("notice-body")!.textContent = text.get("body");
  document.getElementById("notice-open")!.addEventListener("click", () => {
    ipcRenderer.send(noticeActionChannel, "open");
  });
  document.getElementById("notice-dismiss")!.addEventListener("click", () => {
    ipcRenderer.send(noticeActionChannel, "dismiss");
  });
});
