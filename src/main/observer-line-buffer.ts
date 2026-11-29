const maxLineLength = 16_384;

export class ObserverLineBuffer {
  private buffered = "";

  feed(
    text: string,
    onLine: (line: string) => boolean,
    onOverflow: () => void,
  ): void {
    const parts = text.split("\n");
    for (const [index, part] of parts.entries()) {
      if (this.buffered.length + part.length > maxLineLength) {
        this.buffered = "";
        onOverflow();
        return;
      }
      this.buffered += part;
      if (index === parts.length - 1) return;
      const line = this.buffered.replace(/\r$/, "");
      this.buffered = "";
      if (!onLine(line)) return;
    }
  }
}
