"use client";

import { useState } from "react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api } from "@/lib/api";
import type { Approval } from "@/lib/types";

/** The parts of an action people may change, with the API's length limits. The destination is not one of them. */
const fieldsFor = (approval: Approval) =>
  typeof approval.payload.text === "string"
    ? [{ name: "text", label: "Message", max: 3000, rows: 10 }]
    : [{ name: "summary", label: "Issue title", max: 250, rows: 1 }, { name: "description", label: "Issue description", max: 8000, rows: 12 }];

/** Edits the text of a waiting action. The API refuses the change if someone else saved first; the draft is kept then. */
export function ActionTextEditor({ approval, onSaved, onCancel }: { approval: Approval; onSaved: () => void; onCancel: () => void }) {
  const fields = fieldsFor(approval);
  // The text and version the person started from, also when the list refreshes while they type.
  const [version] = useState(approval.version);
  const [draft, setDraft] = useState<Record<string, string>>(() => Object.fromEntries(fields.map((f) => [f.name, String(approval.payload[f.name] ?? "")])));
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function save() {
    setBusy(true);
    setError(null);
    try {
      await api(`/approvals/${approval.id}`, { method: "PATCH", body: JSON.stringify({ version, ...draft }) });
      onSaved();
    } catch (e) {
      setError(e instanceof ApiError ? e : new ApiError(0, "Could not save the text."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="space-y-3 rounded-md border p-3" onSubmit={(e) => { e.preventDefault(); void save(); }}>
      {fields.map((f) => {
        const id = `${f.name}-${approval.id}`;
        const problem = error?.fieldErrors[f.name]?.[0];
        const shared = {
          id, value: draft[f.name], maxLength: f.max, "aria-invalid": problem ? true : undefined, "aria-describedby": `${id}-help`,
          onChange: (e: { target: { value: string } }) => setDraft((d) => ({ ...d, [f.name]: e.target.value })),
        };
        return (
          <div key={f.name} className="space-y-1">
            <Label htmlFor={id}>{f.label}</Label>
            {f.rows === 1 ? <Input {...shared} /> : <Textarea {...shared} rows={f.rows} className="max-h-96" />}
            <p id={`${id}-help`} className={problem ? "text-destructive" : "text-xs text-muted-foreground"}>
              {problem ?? `${draft[f.name].length} of ${f.max} characters`}
            </p>
          </div>
        );
      })}
      <p className="text-xs text-muted-foreground">
        {approval.requiredApprovals > 1 && "Saving a change clears the approvals already given, and you cannot approve the text yourself. "}
        Anything that looks like a password or key is replaced when you save. The original text is kept.
      </p>
      {error && Object.keys(error.fieldErrors).length === 0 && (
        <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
      )}
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={busy}>{busy ? "Saving…" : "Save text"}</Button>
        <Button type="button" variant="outline" disabled={busy} onClick={error?.status === 409 ? onSaved : onCancel}>
          {error?.status === 409 ? "Discard and load the latest" : "Cancel"}
        </Button>
      </div>
    </form>
  );
}
