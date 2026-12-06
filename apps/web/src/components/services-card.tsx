"use client";

import { useState } from "react";
import { Plus, Trash, Pencil } from "lucide-react";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { ProjectRole, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export function ServicesCard({ projectId, myRole, refreshKey = 0 }: { projectId: string; myRole: ProjectRole | null; refreshKey?: number }) {
  const services = useApi<Service[]>(`/projects/${projectId}/services`, refreshKey);
  const [name, setName] = useState("");
  const [language, setLanguage] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const isOwner = myRole === "Owner";

  async function add(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/projects/${projectId}/services`, { method: "POST", body: JSON.stringify({ name, language }) });
      setName(""); setLanguage("");
      services.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not add the service."));
    } finally {
      setBusy(false);
    }
  }

  const [editing, setEditing] = useState<string | null>(null);
  const [newName, setNewName] = useState("");

  async function rename(id: string) {
    setError(null);
    try {
      await api(`/projects/${projectId}/services/${id}`, { method: "PATCH", body: JSON.stringify({ name: newName }) });
      setEditing(null);
      services.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not rename the service."));
    }
  }

  async function remove(id: string) {
    setError(null);
    try {
      await api(`/projects/${projectId}/services/${id}`, { method: "DELETE" });
      services.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not remove the service."));
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Services</CardTitle></CardHeader>
      <CardContent className="space-y-4 text-sm">
        {services.loading && !services.data && <LoadingBlock rows={1} />}
        {services.error && <ErrorBlock message={services.error} onRetry={services.reload} />}
        {services.data && services.data.length === 0 && (
          <p className="text-muted-foreground">No services registered. Add the services that make up this project so incidents and evidence can be mapped to them.</p>
        )}
        {services.data && services.data.length > 0 && (
          <ul aria-label="Project services" className="divide-y rounded-lg border">
            {services.data.map((s) => (
              <li key={s.id} className="flex flex-wrap items-center justify-between gap-2 p-3">
                {editing === s.id ? (
                  <form className="flex flex-1 flex-wrap items-center gap-2" noValidate onSubmit={(e) => { e.preventDefault(); void rename(s.id); }}>
                    <Input aria-label={`New name for ${s.name}`} value={newName} onChange={(e) => setNewName(e.target.value)} className="h-8 max-w-56" autoFocus />
                    <Button type="submit" size="sm" disabled={!newName.trim()}>Save</Button>
                    <Button type="button" size="sm" variant="ghost" onClick={() => setEditing(null)}>Cancel</Button>
                  </form>
                ) : (
                  <span>
                    <span className="font-medium">{s.name}</span>
                    {s.language && <span className="text-muted-foreground"> · {s.language}</span>}
                    {s.previousNames.length > 0 && (
                      <span className="block text-xs text-muted-foreground">Also matches logs and alerts sent as {s.previousNames.join(", ")}</span>
                    )}
                  </span>
                )}
                {isOwner && editing !== s.id && (
                  <Button variant="ghost" size="sm" className="ml-auto" onClick={() => { setEditing(s.id); setNewName(s.name); }}>
                    <Pencil aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    Rename
                  </Button>
                )}
                {isOwner && editing !== s.id && (
                  <ConfirmButton title={`Remove ${s.name}?`}
                                 description={`${s.name} is deleted from this project. Incidents linked to it are kept but no longer show a service.`}
                                 confirmLabel="Remove"
                                 confirmIcon={<Trash aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                 onConfirm={() => void remove(s.id)}>
                    <Trash aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                    Remove
                  </ConfirmButton>
                )}
              </li>
            ))}
          </ul>
        )}
        {isOwner && (
          <form className="flex flex-wrap items-end gap-3" onSubmit={add} noValidate>
            <div className="min-w-48 flex-1 space-y-2">
              <Label htmlFor="service-name">Service name</Label>
              <Input id="service-name" value={name} onChange={(e) => setName(e.target.value)} aria-invalid={!!fieldError(error, "name")} />
            </div>
            <div className="min-w-32 space-y-2">
              <Label htmlFor="service-language">Language (optional)</Label>
              <Input id="service-language" value={language} onChange={(e) => setLanguage(e.target.value)} />
            </div>
            <Button type="submit" disabled={busy || !name.trim()}>
              <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy ? "Adding…" : "Add service"}
            </Button>
          </form>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{fieldError(error, "name") ?? error.message}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
