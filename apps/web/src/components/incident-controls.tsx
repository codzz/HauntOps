"use client";

import { useState } from "react";
import { CircleCheck } from "lucide-react";
import { NativeSelect } from "@/components/native-select";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { Separator } from "@/components/ui/separator";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Incident, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";

/** Properties panel: severity and service on top, then resolve or reopen. Changes save immediately. */
export function IncidentControls({ incident, onChanged }: { incident: Incident; onChanged: () => void }) {
  const services = useApi<Service[]>(`/projects/${incident.projectId}/services`);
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

  const resolved = incident.status === "Resolved";

  return (
    <Card className="gap-4 lg:self-start">
      <CardHeader>
        <CardTitle>Properties</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4">
        <div className="space-y-2">
          <Label htmlFor="edit-severity">Severity</Label>
          <NativeSelect id="edit-severity" value={incident.severity} disabled={busy}
            onChange={(e) => void patch({ severity: e.target.value })}>
            <option>Critical</option>
            <option>High</option>
            <option>Medium</option>
            <option>Low</option>
          </NativeSelect>
        </div>
        <div className="space-y-2">
          <Label htmlFor="edit-service">Affected service</Label>
          <NativeSelect id="edit-service" value={incident.serviceId ?? ""} disabled={busy || !services.data}
            onChange={(e) => void patch(e.target.value ? { serviceId: e.target.value } : { clearService: true })}>
            <option value="">Not set</option>
            {services.data?.map((s) => (
              <option key={s.id} value={s.id}>{s.name}</option>
            ))}
          </NativeSelect>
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
            <Button variant="outline" disabled={busy} onClick={() => void patch({ status: "Open" })}>Reopen</Button>
          </div>
        ) : (
          <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); void patch({ status: "Resolved", resolutionNote: note }); }}>
            <Label htmlFor="resolution-note">Resolution note</Label>
            <Textarea id="resolution-note" rows={3} value={note} onChange={(e) => setNote(e.target.value)}
              placeholder="What fixed it, or why no fix is needed" aria-invalid={!!fieldError(error, "resolutionNote")} />
            {fieldError(error, "resolutionNote") && <p className="text-destructive">{fieldError(error, "resolutionNote")}</p>}
            <Button type="submit" variant="outline" className="w-full" disabled={busy}>Resolve incident</Button>
          </form>
        )}

        {error && !fieldError(error, "resolutionNote") && (
          <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
        )}
      </CardContent>
    </Card>
  );
}
