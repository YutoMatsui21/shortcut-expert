function closesFence(delimiter, suffix, fence) {
  return (
    delimiter &&
    delimiter[0] === fence[0] &&
    delimiter.length >= fence.length &&
    /^[ \t\r]*$/.test(suffix)
  );
}

function opensFence(delimiter, suffix) {
  return delimiter && (delimiter[0] === "~" || !suffix.includes("`"));
}

function issueHeadings(lines) {
  let fence = null;
  return lines.flatMap((line, index) => {
    const matchFence = /^ {0,3}(`{3,}|~{3,})([^\n]*)$/.exec(line);
    const delimiter = matchFence?.[1],
      suffix = matchFence?.[2];
    if (fence) {
      if (closesFence(delimiter, suffix, fence)) fence = null;
      return [];
    }
    if (opensFence(delimiter, suffix)) {
      fence = delimiter;
      return [];
    }
    const match = /^ {0,3}(#{1,6})([ \t][^\r\n]*)?\r?$/.exec(line);
    return match
      ? [
          {
            index,
            level: match[1].length,
            title: (match[2] ?? "").replace(/[ \t]+#+[ \t]*$/, "").trim(),
          },
        ]
      : [];
  });
}
export function issueSection(body, title) {
  const lines = body.split("\n");
  const headings = issueHeadings(lines);
  if (title === undefined)
    return headings.map((h) => "#".repeat(h.level) + " " + h.title).join("\n");
  const matches = headings.filter((h) => h.title === title);
  if (matches.length !== 1)
    throw new Error("Choose exactly one heading from the cached heading list");
  const start = matches[0],
    end =
      headings.find((h) => h.index > start.index && h.level <= start.level)
        ?.index ?? lines.length;
  return lines.slice(start.index, end).join("\n");
}
