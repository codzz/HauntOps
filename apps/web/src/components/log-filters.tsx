"use client";

import { useState } from "react";
import { FunnelX, Search } from "lucide-react";
import { DateTimeField, formatLocalDate } from "@/components/date-time-field";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { LOG_LEVELS, LOG_RANGES, type LogFilterValues, type LogSearch } from "@/lib/use-log-search";

const levelItems = [
  { value: null as string | null, label: "Any level" },
  ...LOG_LEVELS.filter((l) => l !== "trace").map((l) => ({ value: l as string | null, label: l === "fatal" ? "Fatal only" : `${l[0].toUpperCase()}${l.slice(1)} and above` })),
];
const rangeItems = [...Object.entries(LOG_RANGES).map(([value, r]) => ({ value, label: r.label })), { value: "custom", label: "Custom range" }];

/** An ISO time as the local `YYYY-MM-DDTHH:MM` the date field works with. */
function toLocal(iso: string): string {
  if (!iso) return "";
  const d = new Date(iso);
  return `${formatLocalDate(d)}T${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

/** The search form. Nothing is sent while typing: a search can read many records, so it runs when asked. */
export function LogFilters({ projectId, search, onRepeat }: { projectId: string; search: LogSearch; onRepeat: () => void }) {
  const services = useApi<Service[]>(`/projects/${projectId}/services`);
  const [draft, setDraft] = useState<LogFilterValues>({
    q: search.q, service: search.service, level: search.level, range: search.range, from: search.from, to: search.to,
  });
  const [error, setError] = useState<string | null>(null);
  const names = [...new Set((services.data ?? []).flatMap((s) => [s.name, ...s.previousNames]))];
  const set = (patch: Partial<LogFilterValues>) => setDraft((d) => ({ ...d, ...patch }));

  function run(next: LogFilterValues) {
    if (next.range === "custom" && (!next.from || !next.to)) {
      setError("Enter both a start and an end, or choose another time range.");
      return;
    }
    if (next.range === "custom" && Date.parse(next.from) > Date.parse(next.to)) {
      setError("The start is after the end.");
      return;
    }
    setError(null);
    if (!search.apply(next)) onRepeat();
  }
  const toIso = (local: string) => (local ? new Date(local).toISOString() : "");

  return (
    <form role="search" aria-label="Search logs" className="space-y-3" onSubmit={(e) => { e.preventDefault(); run(draft); }} noValidate>
      <div className="flex flex-wrap items-center gap-2">
        <label className="relative w-full sm:w-auto sm:min-w-56 sm:flex-1">
          <span className="sr-only">Text</span>
          <Search aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
          <Input aria-label="Text" placeholder="Text in the message, or a request or trace id" maxLength={200} className="pl-8"
                 value={draft.q} onChange={(e) => set({ q: e.target.value })} />
        </label>
        <Input aria-label="Service" placeholder="Any service" list="log-services" maxLength={200} className="w-44"
               value={draft.service} onChange={(e) => set({ service: e.target.value })} />
        <datalist id="log-services">{names.map((n) => <option key={n} value={n} />)}</datalist>
        <Select items={levelItems} value={draft.level || null} onValueChange={(v) => set({ level: v ?? "" })}>
          <SelectTrigger aria-label="Level" className="w-auto min-w-36"><SelectValue /></SelectTrigger>
          <SelectContent>{levelItems.map((i) => <SelectItem key={i.value ?? "any"} value={i.value}>{i.label}</SelectItem>)}</SelectContent>
        </Select>
        <Select items={rangeItems} value={draft.range} onValueChange={(v) => set({ range: v ?? "24h" })}>
          <SelectTrigger aria-label="Time range" className="w-auto min-w-36"><SelectValue /></SelectTrigger>
          <SelectContent>{rangeItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}</SelectContent>
        </Select>
        <Button type="submit" className="px-3">
          <Search aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Search
        </Button>
        {search.key && (
          <Button type="button" variant="ghost" className="text-muted-foreground"
                  onClick={() => run({ q: "", service: "", level: "", range: "24h", from: "", to: "" })}>
            <FunnelX aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Clear filters
          </Button>
        )}
      </div>
      {draft.range === "custom" && (
        <div className="grid max-w-2xl gap-3 sm:grid-cols-2">
          <div className="space-y-2">
            <Label htmlFor="logs-from">From</Label>
            <DateTimeField id="logs-from" value={toLocal(draft.from)} onChange={(c) => set({ from: toIso(c.value) })} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="logs-to">To</Label>
            <DateTimeField id="logs-to" value={toLocal(draft.to)} onChange={(c) => set({ to: toIso(c.value) })} />
          </div>
        </div>
      )}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    </form>
  );
}
