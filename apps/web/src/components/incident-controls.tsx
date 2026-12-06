"use client";

import { useState } from "react";
import { CircleCheck, RotateCcw, Trash2 } from "lucide-react";
import { useRouter } from "next/navigation";
import { ConfirmButton } from "@/components/confirm-button";
import { SeverityLabel } from "@/components/badges";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Separator } from "@/components/ui/separator";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Incident, Member, Service, Severity } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const severityItems = (["Critical", "High", "Medium", "Low"] as const).map((s) => ({ value: s, label: s }));

/** Properties panel: severity and service on top, then resolve or reopen. Changes save immediately. */
export function IncidentControls({ incident, canDelete = false, onChanged }: { incident: Incident; canDelete?: boolean; onChanged: () => void }) {
  const router = useRouter();
  const services = useApi<Service[]>(`/projects/${incident.projectId}/services`);
  const members = useApi<Member[]>(`/projects/${incident.projectId}/members`);
  const [note, setNote] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function patch(body: Record<string, unknown>) {
    setBusy(true);
    setError(null);
    try {
      await api(`/incidents/${incident.id}`, { method: "PATCH", body: JSON.stringify(body) });
      setNote("");
      onChanged();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not update the incident."));
    } finally {
      setBusy(false);
    }
  }

  async function remove() {
    setBusy(true);
    setError(null);
    try {
      await api(`/incidents/${incident.id}`, { method: "DELETE" });
      router.push(`/incidents?projectId=${incident.projectId}`);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not delete the incident."));
      setBusy(false);
    }
  }

  const resolved = incident.status === "Resolved";
  const memberItems = [{ value: null as string | null, label: "Nobody" }, ...(members.data ?? []).map((m) => ({ value: m.userId as string | null, label: m.displayName }))];
  const serviceItems = [{ value: null as string | null, label: "Not set" }, ...(services.data ?? []).map((s) => ({ value: s.id as string | null, label: s.name }))];

  return (
    <Card className="gap-4 lg:self-start">
      <CardHeader>
        <CardTitle>Properties</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="space-y-2">
          <Label htmlFor="edit-severity">Severity</Label>
          <Select items={severityItems} value={incident.severity} disabled={busy}
            onValueChange={(v) => { if (v) void patch({ severity: v }); }}>
            <SelectTrigger id="edit-severity">
              <SelectValue>{(v: Severity) => <SeverityLabel severity={v} />}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {severityItems.map((i) => (
                <SelectItem key={i.value} value={i.value}><SeverityLabel severity={i.value} /></SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <div className="space-y-2">
          <Label htmlFor="edit-assignee">Assignee</Label>
          <Select items={memberItems} value={incident.assigneeId ?? null} disabled={busy || !members.data}
            onValueChange={(v) => void patch(v ? { assigneeId: v } : { clearAssignee: true })}>
            <SelectTrigger id="edit-assignee">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {memberItems.map((i) => <SelectItem key={i.value ?? "none"} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
        </div>
        <div className="space-y-2">
          <Label htmlFor="edit-service">Affected service</Label>
          <Select items={serviceItems} value={incident.serviceId ?? null} disabled={busy || !services.data}
            onValueChange={(v) => void patch(v ? { serviceId: v } : { clearService: true })}>
            <SelectTrigger id="edit-service">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {serviceItems.map((i) => <SelectItem key={i.value ?? "none"} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
        </div>

        <Separator />

        {resolved ? (
          <div className="space-y-3">
            <p className="flex items-center gap-2 font-medium">
              <CircleCheck aria-hidden className="size-4 text-success" />
              Resolved {incident.resolvedAt ? new Date(incident.resolvedAt).toLocaleString() : ""}
            </p>
            {incident.resolutionNote && (
              <p className="rounded-md border bg-muted/50 p-3 whitespace-pre-wrap" aria-label="Resolution note">{incident.resolutionNote}</p>
            )}
            <Button variant="outline" disabled={busy} onClick={() => void patch({ status: "Open" })}>
              <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Reopen
            </Button>
          </div>
        ) : (
          <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); void patch({ status: "Resolved", resolutionNote: note }); }}>
            <Label htmlFor="resolution-note">Resolution note</Label>
            <Textarea id="resolution-note" rows={3} value={note} onChange={(e) => setNote(e.target.value)}
              placeholder="What fixed it, or why no fix is needed" aria-invalid={!!fieldError(error, "resolutionNote")} />
            {fieldError(error, "resolutionNote") && <p className="text-destructive">{fieldError(error, "resolutionNote")}</p>}
            <Button type="submit" variant="outline" className="w-full" disabled={busy}>
              <CircleCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Resolve incident
            </Button>
          </form>
        )}

        {canDelete && (
          <>
            <Separator />
            <ConfirmButton size="default" className="w-full" disabled={busy}
                           title="Delete this incident?"
                           description="The incident and everything recorded for it are deleted for good: investigations, evidence, reports and proposed actions. The audit entry that records the deletion is kept."
                           confirmLabel="Delete incident"
                           confirmIcon={<Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                           onConfirm={() => void remove()}>
              <Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Delete incident
            </ConfirmButton>
          </>
        )}
        {error && !fieldError(error, "resolutionNote") && (
          <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
        )}
      </CardContent>
    </Card>
  );
}
