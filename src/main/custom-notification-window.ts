import { join } from "node:path";
import { app, BrowserWindow, screen } from "electron";

export function createNotificationWindow(): BrowserWindow {
  const area = screen.getPrimaryDisplay().workArea;
  const margin = 16;
  const width = Math.min(400, area.width - margin * 2);
  const height = Math.min(164, area.height - margin * 2);
  return new BrowserWindow({
    x: area.x + area.width - width - margin,
    y: area.y + area.height - height - margin,
    width,
    height,
    title: "Shortcut Expert",
    show: false,
    frame: false,
    transparent: true,
    focusable: false,
    skipTaskbar: true,
    alwaysOnTop: true,
    resizable: false,
    movable: false,
    minimizable: false,
    maximizable: false,
    fullscreenable: false,
    webPreferences: {
      preload: join(__dirname, "../preload/notification.cjs"),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
    },
  });
}

export function loadNotificationWindow(
  window: BrowserWindow,
  text: { title: string; body: string },
): Promise<void> {
  window.webContents.setWindowOpenHandler(() => ({ action: "deny" }));
  window.webContents.on("will-navigate", (event) => event.preventDefault());
  const devServer = !app.isPackaged && process.env.ELECTRON_RENDERER_URL;
  if (devServer) {
    const url = new URL("notification.html", devServer);
    url.search = new URLSearchParams(text).toString();
    return window.loadURL(url.href);
  }
  return window.loadFile(join(__dirname, "../renderer/notification.html"), {
    query: text,
  });
}
