import { execFile } from "node:child_process";
import { promisify } from "node:util";
import { ValidationFailure } from "./windows-e2e-driver.mjs";

const exec = promisify(execFile);

function runWinApp(executable, args, timeout, signal) {
  return exec(executable, args, {
    env: { ...process.env, WINAPP_CLI_TELEMETRY_OPTOUT: "1" },
    windowsHide: true,
    timeout,
    signal,
  });
}

export async function winAppVersion(executable, signal) {
  try {
    const { stdout } = await runWinApp(
      executable,
      ["--version"],
      15_000,
      signal,
    );
    const version = stdout
      .split(/\r?\n/)
      .map((line) => line.trim())
      .find((line) => /^\d+\.\d+\.\d+(?:-[\w.-]+)?$/.test(line));
    if (version) return version;
  } catch {
    // Report a bounded reason without copying arbitrary CLI output into the results.
  }
  throw new ValidationFailure("winapp-unavailable", "unavailable");
}

// Compare independent sources. An incomplete UIA tree, unknown slot or
// changed taskbar handle cannot authorize input.
async function winAppTaskbarSlot(
  executable,
  { taskbar, appId, pointer, empty },
  signal,
) {
  try {
    const { stdout } = await runWinApp(
      executable,
      ["ui", "inspect", "-w", String(taskbar), "--depth", "12", "--json"],
      4000,
      signal,
    );
    const { windows } = JSON.parse(stdout);
    const window = windows.find(({ hwnd }) => Number(hwnd) === taskbar);
    return fixtureTaskbarSlot(window?.elements, appId, pointer, empty);
  } catch {
    signal.throwIfAborted();
    return 0;
  }
}

async function observerTaskbarSlot(
  executable,
  { taskbar, appId, empty },
  signal,
) {
  try {
    const request = exec(
      executable,
      ["--taskbar-worker", String(process.pid)],
      {
        windowsHide: true,
        timeout: 4000,
        signal,
      },
    );
    request.child.stdin.on("error", () => {});
    request.child.stdin.end("snapshot\n");
    const { stdout } = await request;
    const { Root, Items, Error: error } = JSON.parse(stdout);
    if (error || Root !== taskbar) return 0;
    if (empty) return Items.length > 0 && Items.length < 10 ? 10 : 0;
    return (
      Items.findIndex(
        ({ Id }) => Id.slice(6).trim().toLowerCase() === appId.toLowerCase(),
      ) + 1
    );
  } catch {
    signal.throwIfAborted();
    return 0;
  }
}

export function fixtureTaskbarSlot(
  elements,
  appId,
  pointer = false,
  empty = false,
) {
  const slots = orderedSlots(elements);
  if (!slots) return 0;
  if (empty) return slots.length > 0 && slots.length < 10 ? 10 : 0;
  const slot =
    slots.findIndex(({ id }) => id.slice(6).trim() === appId.toLowerCase()) + 1;
  if (slot === 0 || slot > 10) return 0;
  return pointer ? slotCenter(slots[slot - 1], slot) : slot;
}

function orderedSlots(elements) {
  const slots = taskbarButtons(elements);
  if (!slots) return null;
  if (new Set(slots.map(({ id }) => id)).size !== slots.length) return null;
  slots.sort((a, b) => a.x - b.x);
  if (slots.some((item, index) => index > 0 && slots[index - 1].end > item.x))
    return null;
  return slots;
}

function slotCenter(item, slot) {
  if (!Number.isFinite(item.y) || !(item.height > 0)) return 0;
  return {
    slot,
    x: Math.floor((item.x + item.end) / 2),
    y: Math.floor(item.y + item.height / 2),
  };
}

function taskbarButtons(elements) {
  if (!Array.isArray(elements)) return null;
  const nodes = expandTree(elements);
  if (nodes.some(incompleteTaskbarNode)) return null;
  const slots = nodes.map(readTaskbarButton).filter((slot) => slot !== null);
  return slots.includes(false) ? null : slots;
}

function expandTree(elements) {
  const pending = [...elements];
  for (const element of pending) pending.push(...(element.children ?? []));
  return pending;
}

function incompleteTaskbarNode(element) {
  if (element.hasMoreChildren) return true;
  return (
    element.isOffscreen === false &&
    element.automationId?.toLowerCase().includes("overflow")
  );
}

function readTaskbarButton(element) {
  const id = element.automationId?.toLowerCase() ?? "";
  const app = id.startsWith("appid:");
  const button =
    element.className?.toLowerCase().includes("tasklistbutton") ?? false;
  if (app !== button) return false;
  if (!app) return null;
  if (!usableTaskbarButton(element)) return false;
  return {
    id,
    x: element.x,
    end: element.x + element.width,
    y: element.y,
    height: element.height,
  };
}

function usableTaskbarButton({ isOffscreen, isEnabled, x, width }) {
  return (
    isOffscreen === false &&
    isEnabled === true &&
    Number.isFinite(x) &&
    width > 0
  );
}

export function taskbarPointer(action) {
  return action === "taskbar-click" || action === "taskbar-cold";
}

export async function matchingTaskbarSlot(
  { winapp, observer, signal },
  target,
  pointer,
) {
  const cli = await winAppTaskbarSlot(winapp, { ...target, pointer }, signal);
  const native = await observerTaskbarSlot(observer, target, signal);
  if (!cli || (pointer ? cli.slot : cli) !== native) return null;
  return pointer ? cli : { slot: cli };
}
