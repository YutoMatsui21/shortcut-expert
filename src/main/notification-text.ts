import type { ShortcutNotice } from "../shared/coach.ts";

export function notificationText(value: ShortcutNotice) {
  const items = value.items ?? [value];
  if (items.length === 1)
    return { title: items[0].shortcut, body: items[0].label };
  const lines = items
    .slice(0, 2)
    .map((item) => `${item.label}: ${item.shortcut}`);
  if (items.length > 2) lines.push(`ほか${items.length - 2}件のショートカット`);
  return { title: "ショートカットのヒント", body: lines.join("\n") };
}
