"use client";

import { useEffect, useState } from "react";
import { Power, PowerOff, Save } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { Facts } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Separator } from "@/components/ui/separator";
import { ApiError, api, fieldError } from "@/lib/api";
import type { DataOrigin, DetectionLevel, DetectionOverview, DetectionSettings, DetectorStatus, LookBackState, ProjectRole } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const levelItems: { value: DetectionLevel; label: string }[] = [
  { value: "warn", label: "Warning" },
  { value: "error", label: "Error" },
  { value: "fatal", label: "Fatal" },
];

const levelLabel = (level: DetectionLevel) => levelItems.find((i) => i.value === level)?.label ?? level;

type NumberField = "threshold" | "windowMinutes" | "lookBackHours" | "cooldownMinutes";

/** The numeric settings with the ranges the API accepts (DetectionEndpoints). */
const numberFields: { key: NumberField; label: string; unit: string; min: number; max: number }[] = [
  { key: "threshold", label: "Records per burst", unit: "records", min: 2, max: 10_000 },
  { key: "windowMinutes", label: "Window (minutes)", unit: "minutes", min: 1, max: 60 },
  { key: "lookBackHours", label: "Look-back when turned on (hours)", unit: "hours", min: 0, max: 168 },
  { key: "cooldownMinutes", label: "Cooldown after resolution (minutes)", unit: "minutes", min: 0, max: 1_440 },
];

const lookBackLabels: Record<LookBackState, string> = {
  NotStarted: "Not started",
  Skipped: "Skipped: look-back is 0",
  Running: "Running",
  Completed: "Completed",
  Stopped: "Stopped",
  Failed: "Failed",
};

/** The status is re-read from the API at this interval while detection is on. Nothing is animated in between. */
const POLL_MS = 30_000;

type Draft = { minimumLevel: DetectionLevel } & Record<NumberField, string>;

function toDraft(s: DetectionSettings): Draft {
  return {
    minimumLevel: s.minimumLevel,
    threshold: String(s.threshold),
    windowMinutes: String(s.windowMinutes),
    lookBackHours: String(s.lookBackHours),
    cooldownMinutes: String(s.cooldownMinutes),
  };
}

/** Client-side range checks, the same ranges and wording as the API. Returns one message per failing field. */
function validate(draft: Draft): Partial<Record<NumberField, string>> {
  const errors: Partial<Record<NumberField, string>> = {};
  for (const f of numberFields) {
    const text = draft[f.key].trim();
    const value = Number(text);
    if (!/^\d+$/.test(text) || value < f.min || value > f.max) {
      errors[f.key] = `Enter a whole number from ${f.min.toLocaleString()} to ${f.max.toLocaleString()} ${f.unit}.`;
    }
  }
  return errors;
}

function when(value: string | null, fallback: string) {
  return value ? new Date(value).toLocaleString() : fallback;
}

function counts(last: number, total: number) {
  return `${last.toLocaleString()} in the last run, ${total.toLocaleString()} in total`;
}

function lookBackSummary(status: DetectorStatus) {
  const lb = status.lookBack;
  const parts = [lookBackLabels[lb.state]];
  if (lb.state === "NotStarted" && lb.due) parts.push("it runs with the next detector run");
  if (lb.from && lb.until) parts.push(`logs from ${when(lb.from, "")} to ${when(lb.until, "")}`);
  else if (lb.until) parts.push(`logs stored before ${when(lb.until, "")}`);
  if (lb.state !== "NotStarted" && lb.state !== "Skipped") {
    parts.push(`${lb.scanned.toLocaleString()} records scanned`, `${lb.opened.toLocaleString()} incidents opened`);
  }
  return parts.join(" · ");
}

function StatusView({ status, enabled }: { status: DetectorStatus; enabled: boolean }) {
  if (!status.lastRunAt) {
    return (
      <EmptyBlock
        title="Detection has not run yet"
        description={enabled
          ? "The detector picks up this project in the background. Its results appear here after the first run."
          : "Nothing has been scanned. Results appear here after detection is turned on and runs for the first time."}
      />
    );
  }
  return (
    <div className="space-y-3">
      <Facts
        items={[
          { label: "Last run", value: when(status.lastRunAt, "Never") },
          { label: "Last success", value: when(status.lastSuccessAt, "No successful run yet") },
          { label: "Next run", value: enabled ? when(status.nextRunAt, "Not scheduled yet") : "Not scheduled, detection is off" },
          { label: "Records scanned", value: <span className="tabular-nums">{counts(status.recordsScannedLast, status.recordsScannedTotal)}</span> },
          { label: "Incidents opened", value: <span className="tabular-nums">{counts(status.incidentsOpenedLast, status.incidentsOpenedTotal)}</span> },
          { label: "Bursts linked to an existing incident", value: <span className="tabular-nums">{counts(status.burstsLinkedLast, status.burstsLinkedTotal)}</span> },
          { label: "Bursts not opened (limit reached)", value: <span className="tabular-nums">{counts(status.burstsLimitedLast, status.burstsLimitedTotal)}</span> },
          { label: "Records pending", value: status.pending ? "Yes, more records wait for the next run" : "No" },
          { label: "Look-back scan", value: lookBackSummary(status) },
        ]}
      />
      {status.lastError && (
        <Alert variant="destructive" role="alert">
          <AlertTitle>Last error{status.lastErrorAt ? `, ${when(status.lastErrorAt, "")}` : ""}</AlertTitle>
          <AlertDescription className="break-words">{status.lastError}</AlertDescription>
        </Alert>
      )}
    </div>
  );
}

/**
 * Settings and status of the log detector for one project. Every member sees them; owners can change them. Turning
 * detection on asks first, because it scans stored logs and may open incidents. Values come from the API only.
 */
export function DetectionCard({ projectId, myRole, projectOrigin, autoInvestigate = false }: {
  projectId: string; myRole: ProjectRole | null; projectOrigin: DataOrigin; autoInvestigate?: boolean;
}) {
  const [tick, setTick] = useState(0);
  const overview = useApi<DetectionOverview>(`/projects/${projectId}/detection/settings`, tick);
  // The PUT response, shown while the re-read it triggered is in flight, so the form does not flash the old values.
  const [saved, setSaved] = useState<{ tick: number; data: DetectionOverview } | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const isOwner = myRole === "Owner";

  const data = saved && saved.tick === tick && overview.loading ? saved.data : overview.data;
  const enabled = data?.settings.enabled ?? false;

  useEffect(() => {
    if (!enabled) return;
    const timer = setInterval(() => setTick((t) => t + 1), POLL_MS);
    return () => clearInterval(timer);
  }, [enabled]);

  const form = draft ?? (data ? toDraft(data.settings) : null);
  const clientErrors = form ? validate(form) : {};
  const invalid = Object.keys(clientErrors).length > 0;
  const dirty = !!form && !!data && JSON.stringify(form) !== JSON.stringify(toDraft(data.settings));

  function edit(patch: Partial<Draft>) {
    if (form) setDraft({ ...form, ...patch });
  }

  async function save(nextEnabled: boolean) {
    if (!form || invalid) return;
    setBusy(true);
    setError(null);
    try {
      const body = {
        enabled: nextEnabled,
        minimumLevel: form.minimumLevel,
        threshold: Number(form.threshold),
        windowMinutes: Number(form.windowMinutes),
        lookBackHours: Number(form.lookBackHours),
        cooldownMinutes: Number(form.cooldownMinutes),
      };
      const result = await api<DetectionOverview>(`/projects/${projectId}/detection/settings`, { method: "PUT", body: JSON.stringify(body) });
      const next = tick + 1;
      setSaved({ tick: next, data: result });
      setDraft(null);
      setTick(next);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not save the detection settings."));
    } finally {
      setBusy(false);
    }
  }

  const lookBack = form ? Number(form.lookBackHours) : 0;
  const afterwards = autoInvestigate
    ? "Auto-investigate is on for this project, so each incident opened this way also starts an investigation."
    : "No investigation starts automatically. A person decides when to investigate.";
  const enableDescription = lookBack > 0
    ? `HauntOps scans the log records stored in the last ${lookBack.toLocaleString()} hours and may open incidents for the bursts it finds. New log records are then checked in the background and may open incidents too. ${afterwards}`
    : `The look-back is 0 hours, so logs already stored are not scanned. New log records are checked in the background and may open incidents. ${afterwards}`;

  // API errors that do not belong to one of the form fields, for example a malformed body or a 403.
  const formFields = ["enabled", "minimumLevel", ...numberFields.map((f) => f.key)];
  const otherFieldErrors = error
    ? Object.entries(error.fieldErrors).filter(([k]) => !formFields.some((f) => f.toLowerCase() === k.toLowerCase())).flatMap(([, v]) => v)
    : [];

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          Detect incidents from logs
          {data && <Badge variant="outline">{enabled ? "On" : "Off"}</Badge>}
          <OriginBadge origin={projectOrigin} />
        </CardTitle>
        <CardDescription>
          Opens an incident when stored log records show a burst: at least the set number of records with the same service and
          message pattern in one window. It reads only stored records, calls no model and starts no investigation.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-5 text-sm">
        {overview.loading && !data && <LoadingBlock rows={2} />}
        {overview.error && !data && <ErrorBlock message={overview.error} onRetry={overview.reload} />}

        {data && form && (
          <>
            <section aria-labelledby="detection-settings-heading" className="space-y-3">
              <h3 id="detection-settings-heading" className="font-medium">Settings</h3>
              {isOwner ? (
                <form className="space-y-4" noValidate onSubmit={(e) => { e.preventDefault(); void save(enabled); }}>
                  <div className="grid gap-4 sm:grid-cols-2">
                    <div className="space-y-1.5">
                      <Label htmlFor="detection-level">Minimum level</Label>
                      <Select items={levelItems} value={form.minimumLevel} onValueChange={(v) => { if (v) edit({ minimumLevel: v }); }}>
                        <SelectTrigger id="detection-level" aria-invalid={!!fieldError(error, "minimumLevel")}
                                       aria-describedby={fieldError(error, "minimumLevel") ? "detection-level-hint detection-level-error" : "detection-level-hint"}>
                          <SelectValue />
                        </SelectTrigger>
                        <SelectContent>
                          {levelItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
                        </SelectContent>
                      </Select>
                      <p id="detection-level-hint" className="text-xs text-muted-foreground">Records at this level or higher count.</p>
                      {fieldError(error, "minimumLevel") && (
                        <p id="detection-level-error" className="text-xs text-destructive">{fieldError(error, "minimumLevel")}</p>
                      )}
                    </div>
                    {numberFields.map((f) => {
                      const message = clientErrors[f.key] ?? fieldError(error, f.key);
                      const id = `detection-${f.key}`;
                      return (
                        <div key={f.key} className="space-y-1.5">
                          <Label htmlFor={id}>{f.label}</Label>
                          <Input id={id} inputMode="numeric" autoComplete="off" className="tabular-nums"
                                 value={form[f.key]} onChange={(e) => edit({ [f.key]: e.target.value })}
                                 aria-invalid={!!message} aria-describedby={message ? `${id}-hint ${id}-error` : `${id}-hint`} />
                          <p id={`${id}-hint`} className="text-xs text-muted-foreground">
                            {f.min.toLocaleString()} to {f.max.toLocaleString()} {f.unit}
                          </p>
                          {message && <p id={`${id}-error`} className="text-xs text-destructive">{message}</p>}
                        </div>
                      );
                    })}
                  </div>
                  {fieldError(error, "enabled") && <p className="text-xs text-destructive">{fieldError(error, "enabled")}</p>}
                  <div className="flex flex-wrap items-center gap-2">
                    <Button type="submit" variant={enabled ? "default" : "outline"} disabled={busy || invalid || !dirty}>
                      <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                      {busy ? "Saving…" : "Save settings"}
                    </Button>
                    {enabled ? (
                      <Button type="button" variant="outline" disabled={busy || invalid} onClick={() => void save(false)}>
                        <PowerOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                        Turn off detection
                      </Button>
                    ) : (
                      <ConfirmButton variant="default" size="default" confirmVariant="default" disabled={busy || invalid}
                                     title="Turn on log detection?"
                                     description={enableDescription}
                                     confirmLabel="Turn on detection"
                                     confirmIcon={<Power aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                     onConfirm={() => void save(true)}>
                        <Power aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                        Turn on detection
                      </ConfirmButton>
                    )}
                  </div>
                  {enabled && (
                    <p className="text-xs text-muted-foreground">Turning detection off opens and links no further incidents. Incidents it already opened stay as they are.</p>
                  )}
                </form>
              ) : (
                <>
                  <Facts
                    items={[
                      { label: "Detection", value: enabled ? "On" : "Off" },
                      { label: "Minimum level", value: levelLabel(data.settings.minimumLevel) },
                      ...numberFields.map((f) => ({ label: f.label, value: <span className="tabular-nums">{data.settings[f.key].toLocaleString()}</span> })),
                    ]}
                  />
                  <p className="text-xs text-muted-foreground">Only project owners can change these settings.</p>
                </>
              )}
            </section>

            <Separator />

            <section aria-labelledby="detection-status-heading" aria-live="polite" className="space-y-3">
              <h3 id="detection-status-heading" className="font-medium">Status</h3>
              <StatusView status={data.status} enabled={enabled} />
            </section>
          </>
        )}

        {error && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>
              <p>{error.message}</p>
              {otherFieldErrors.map((m) => <p key={m}>{m}</p>)}
            </AlertDescription>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
