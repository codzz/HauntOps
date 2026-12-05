// Pure helpers for the start-time field. Each function is self-contained (no imports, no outside references), so the
// e2e suite can run its source inside the browser to check it in a given time zone.

/**
 * Parses a 24-hour time typed as `H:MM`, `HH:MM`, `HMM` or `HHMM` (hours 0-23, minutes 0-59) and returns it as
 * `HH:MM`, or `null` when the text is not such a time.
 */
export function parseTime(text: string): string | null {
  const match = /^(\d{1,2}):(\d{2})$/.exec(text.trim()) ?? /^(\d{1,2})(\d{2})$/.exec(text.trim());
  if (!match) return null;
  const hours = Number(match[1]);
  const minutes = Number(match[2]);
  if (hours > 23 || minutes > 59) return null;
  return `${String(hours).padStart(2, "0")}:${String(minutes).padStart(2, "0")}`;
}

/** Formats a date as `YYYY-MM-DD` from its local calendar day. Never `toISOString()`, which would use the UTC day. */
export function formatLocalDate(date: Date): string {
  const y = String(date.getFullYear()).padStart(4, "0");
  const m = String(date.getMonth() + 1).padStart(2, "0");
  const d = String(date.getDate()).padStart(2, "0");
  return `${y}-${m}-${d}`;
}

/** Splits a local `YYYY-MM-DDTHH:MM` string into a local-midnight date and the `HH:MM` part. */
export function splitLocalDateTime(value: string): { date: Date | undefined; time: string } {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}:\d{2})$/.exec(value);
  if (!match) return { date: undefined, time: "" };
  return { date: new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3])), time: match[4]! };
}
