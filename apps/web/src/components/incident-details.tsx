"use client";

import { useState } from "react";
import { Pencil, Save } from "lucide-react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Incident } from "@/lib/types";

/** "What happened", with an editor for the title and description. Any project member can correct them; edits are recorded. */
export function IncidentDetails({ incident, onChanged }: { incident: Incident; onChanged: () => void }) {
  const [editing, setEditing] = useState(false);
  const [title, setTitle] = useState(incident.title);
  const [description, setDescription] = useState(incident.description);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function save(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/incidents/${incident.id}`, { method: "PATCH", body: JSON.stringify({ title, description }) });
      setEditing(false);
      onChanged();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not save the incident."));
    } finally {
      setBusy(false);
    }
  }

  if (!editing) {
    return (
      <div className="space-y-1.5">
        <div className="flex items-center justify-between gap-2">
          <h2 className="text-sm font-semibold">What happened</h2>
          <Button variant="ghost" size="sm" onClick={() => { setTitle(incident.title); setDescription(incident.description); setEditing(true); }}>
            <Pencil aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Edit
          </Button>
        </div>
        <p className="leading-6 whitespace-pre-wrap">{incident.description}</p>
      </div>
    );
  }
  const field = (k: string) => fieldError(error, k);
  return (
    <form className="space-y-3" onSubmit={save} noValidate>
      <div className="space-y-2">
        <Label htmlFor="edit-title">Title</Label>
        <Input id="edit-title" value={title} onChange={(e) => setTitle(e.target.value)} aria-invalid={!!field("title")} />
        {field("title") && <p className="text-sm text-destructive">{field("title")}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor="edit-description">What happened</Label>
        <Textarea id="edit-description" rows={6} value={description} onChange={(e) => setDescription(e.target.value)} aria-invalid={!!field("description")} />
        {field("description") && <p className="text-sm text-destructive">{field("description")}</p>}
      </div>
      <p className="text-xs text-muted-foreground">An investigation that already ran keeps the text it read. Investigate again to use the new text.</p>
      {error && Object.keys(error.fieldErrors).length === 0 && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
      <div className="flex gap-2">
        <Button type="submit" disabled={busy}>
          <Save aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy ? "Saving…" : "Save"}
        </Button>
        <Button type="button" variant="ghost" onClick={() => setEditing(false)}>Cancel</Button>
      </div>
    </form>
  );
}
