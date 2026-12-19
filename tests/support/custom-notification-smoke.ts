import assert from "node:assert/strict";
import { once } from "node:events";
import { BrowserWindow, nativeTheme, screen } from "electron";
import type { ShortcutNotice } from "../../src/shared/coach.ts";

type Notices = {
  show(value: ShortcutNotice): Promise<boolean>;
  dispose(): void;
};

const sample: ShortcutNotice = {
  operation: "W03",
  shortcut: "Win + ↑",
  label: "ウィンドウを最大化する",
};

async function showNotice(main: BrowserWindow, notices: Notices) {
  assert.equal(await notices.show(sample), true);
  const windows = BrowserWindow.getAllWindows().filter((win) => win !== main);
  assert.equal(windows.length, 1);
  const [notice] = windows;
  assert.equal(notice.isVisible(), true);
  assert.equal(notice.isFocusable(), false);
  assert.equal(notice.isFocused(), false);
  assert.equal(notice.isAlwaysOnTop(), true);
  const area = screen.getPrimaryDisplay().workArea;
  const { x, y, width, height } = notice.getBounds();
  assert.equal(x + width, area.x + area.width - 16);
  assert.equal(y + height, area.y + area.height - 16);
  return notice;
}

async function checkContent(notice: BrowserWindow, dark: boolean) {
  const page: unknown = await notice.webContents
    .executeJavaScript(`(async () => {
    const icon = new Image();
    const background = getComputedStyle(document.querySelector(".sender-icon")).backgroundImage;
    icon.src = background.slice(5, -2);
    await icon.decode();
    return [
    document.querySelector(".sender").textContent.trim(),
    icon.naturalWidth > 0,
    document.querySelector("#notice-title").textContent,
    document.querySelector("#notice-body").textContent,
    document.querySelector("#notice-dismiss").getAttribute("aria-label"),
    matchMedia("(prefers-color-scheme: dark)").matches,
    getComputedStyle(document.querySelector("#notice-open")).color
    ];
  })()`);
  assert.deepEqual(page, [
    "Shortcut Expert",
    true,
    sample.shortcut,
    sample.label,
    "通知を閉じる",
    dark,
    dark ? "rgb(245, 247, 251)" : "rgb(27, 34, 49)",
  ]);
}

async function click(notice: BrowserWindow, target: "open" | "dismiss") {
  const closed = once(notice, "closed");
  // Clicking destroys the WebContents before it may return the JavaScript result.
  void notice.webContents
    .executeJavaScript(`document.getElementById("notice-${target}").click()`)
    .catch(() => {});
  await closed;
}

export async function runCustomNotificationSmoke(
  main: BrowserWindow,
  notices: Notices,
) {
  const theme = nativeTheme.themeSource;
  main.hide();
  try {
    nativeTheme.themeSource = "light";
    const expiring = await showNotice(main, notices);
    const shown = performance.now();
    await checkContent(expiring, false);
    await once(expiring, "closed");
    assert.ok(performance.now() - shown >= 3900);
    assert.equal(main.isVisible(), false);

    nativeTheme.themeSource = "dark";
    const dismissed = await showNotice(main, notices);
    await checkContent(dismissed, true);
    await click(dismissed, "dismiss");
    assert.equal(main.isVisible(), false);

    main.show();
    main.minimize();
    assert.equal(main.isMinimized(), true);
    await click(await showNotice(main, notices), "open");
    assert.equal(main.isVisible(), true);
    assert.equal(main.isMinimized(), false);
    assert.deepEqual(BrowserWindow.getAllWindows(), [main]);

    const replaced = await showNotice(main, notices);
    const last = await showNotice(main, notices);
    assert.equal(replaced.isDestroyed(), true);
    notices.dispose();
    assert.equal(last.isDestroyed(), true);
    return { customNotificationWindow: true };
  } finally {
    notices.dispose();
    nativeTheme.themeSource = theme;
  }
}
