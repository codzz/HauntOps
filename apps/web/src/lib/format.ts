const relative = new Intl.RelativeTimeFormat("en", { numeric: "auto" });

/** "12 minutes ago", "yesterday", or a date once it is more than a week old. `now` comes from `useMinute()`. */
export function timeAgo(iso: string, now: number): string {
  const then = new Date(iso).getTime();
  if (!now || Number.isNaN(then)) return new Date(iso).toLocaleString();
  const seconds = Math.round((then - now) / 1000);
  const abs = Math.abs(seconds);
  if (abs < 60) return "just now";
  if (abs < 3_600) return relative.format(Math.round(seconds / 60), "minute");
  if (abs < 86_400) return relative.format(Math.round(seconds / 3_600), "hour");
  if (abs < 7 * 86_400) return relative.format(Math.round(seconds / 86_400), "day");
  return new Date(iso).toLocaleDateString(undefined, { month: "short", day: "numeric", year: "numeric" });
}

/** "Good morning", "Good afternoon" or "Good evening" for a local hour (0 to 23). */
export function partOfDay(hour: number): string {
  if (hour < 12) return "Good morning";
  if (hour < 18) return "Good afternoon";
  return "Good evening";
}
