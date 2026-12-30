import assert from "node:assert/strict";
import type { BrowserWindow } from "electron";
export async function waitForLearning(
  window: BrowserWindow,
  condition: string,
): Promise<void> {
  const passed = await window.webContents
    .executeJavaScript(`new Promise(resolve => {
    const end = Date.now() + 4000; const timer = setInterval(() => {
      if (${condition}) { clearInterval(timer); resolve(true); }
      else if (Date.now() > end) { clearInterval(timer); resolve(false); }
    }, 25);
  })`);
  assert.equal(passed, true, condition);
}
export async function selectPage(
  window: BrowserWindow,
  page: "記録" | "ショートカット一覧",
): Promise<void> {
  await window.webContents.executeJavaScript(
    `document.querySelector('nav button[aria-label="${page}"]').click()`,
  );
  await waitForLearning(
    window,
    `document.querySelector('nav button[aria-label="${page}"]').getAttribute('aria-current') === 'page'`,
  );
}
export async function waitFor(
  window: BrowserWindow,
  condition: string,
  stage: string,
): Promise<void> {
  await window.webContents.executeJavaScript(`new Promise((resolve,reject)=> {
    const end=Date.now()+3000; const timer=setInterval(()=> {
      if(${condition}) { clearInterval(timer);resolve(true); }
      else if(Date.now()>end) { clearInterval(timer);reject(new Error(${JSON.stringify(stage)})); }
    },25);
  })`);
}
