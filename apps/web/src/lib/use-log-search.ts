import { usePathname, useRouter, useSearchParams } from "next/navigation";

export const LOG_LEVELS = ["trace", "debug", "info", "warn", "error", "fatal"] as const;
export const LOG_RANGES: Record<string, { label: string; hours: number }> = {
  "1h": { label: "Last hour", hours: 1 },
  "24h": { label: "Last 24 hours", hours: 24 },
  "7d": { label: "Last 7 days", hours: 24 * 7 },
  "30d": { label: "Last 30 days", hours: 24 * 30 },
};
const DEFAULT_RANGE = "24h";

export interface LogFilterValues {
  q: string;
  service: string;
  level: string;
  /** A key of LOG_RANGES, or "custom" when `from` and `to` are set. */
  range: string;
  /** ISO times, only for a custom range. */
  from: string;
  to: string;
}

export interface LogSearch extends LogFilterValues {
  /** Changes when any filter changes. */
  key: string;
  /** Puts the filters in the URL. False when they are the ones already there. */
  apply(next: LogFilterValues): boolean;
}

const isTime = (value: string) => value !== "" && !Number.isNaN(Date.parse(value));

/** Drops values the page does not know and defaults, so a stale link still opens and the plain view has a clean address. */
function toParams(v: LogFilterValues): URLSearchParams {
  const params = new URLSearchParams();
  if (v.q.trim()) params.set("q", v.q.trim());
  if (v.service.trim()) params.set("service", v.service.trim());
  if ((LOG_LEVELS as readonly string[]).includes(v.level)) params.set("level", v.level);
  if (v.range === "custom" && isTime(v.from) && isTime(v.to)) {
    params.set("from", v.from);
    params.set("to", v.to);
  } else if (v.range in LOG_RANGES && v.range !== DEFAULT_RANGE) params.set("range", v.range);
  return params;
}

/** The log search's filters, kept in the URL. */
export function useLogSearch(): LogSearch {
  const url = useSearchParams();
  const pathname = usePathname();
  const router = useRouter();
  const get = (name: string) => url.get(name) ?? "";
  const custom = isTime(get("from")) && isTime(get("to"));
  const range = get("range");
  const values: LogFilterValues = {
    q: get("q"),
    service: get("service"),
    level: (LOG_LEVELS as readonly string[]).includes(get("level")) ? get("level") : "",
    range: custom ? "custom" : range in LOG_RANGES ? range : DEFAULT_RANGE,
    from: custom ? get("from") : "",
    to: custom ? get("to") : "",
  };
  const key = toParams(values).toString();
  return {
    ...values,
    key,
    apply(next) {
      const query = toParams(next).toString();
      if (query === key) return false;
      router.push(query ? `${pathname}?${query}` : pathname, { scroll: false });
      return true;
    },
  };
}

/** The API path for a search's first page. A relative range is resolved when the request is made. */
export function logSearchPath(projectId: string, v: LogFilterValues, now: number): string {
  const params = toParams({ ...v, range: v.range === "custom" ? "custom" : DEFAULT_RANGE });
  if (v.range !== "custom") {
    params.set("from", new Date(now - LOG_RANGES[v.range].hours * 3_600_000).toISOString());
    params.set("to", new Date(now).toISOString());
  }
  return `/projects/${projectId}/logs?${params.toString()}`;
}

/** The Logs page around an incident's start: half an hour before to an hour after, for its service when it has one. */
export function incidentLogsHref(incident: { projectId: string; serviceName: string | null; occurredAt: string | null; createdAt: string }): string {
  const start = Date.parse(incident.occurredAt ?? incident.createdAt);
  const params = toParams({
    q: "", service: incident.serviceName ?? "", level: "", range: "custom",
    from: new Date(start - 30 * 60_000).toISOString(), to: new Date(start + 60 * 60_000).toISOString(),
  });
  return `/projects/${incident.projectId}/logs?${params.toString()}`;
}
