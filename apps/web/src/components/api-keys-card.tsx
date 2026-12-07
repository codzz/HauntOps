"use client";

import { useState } from "react";
import { KeyRound, Plus, Trash2 } from "lucide-react";
import { ConfirmButton } from "@/components/confirm-button";
import { CopyLink } from "@/components/copy-link";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { ApiError, api, fieldError } from "@/lib/api";
import type { ApiKey, CreatedApiKey } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const EXPIRY = [
  { value: "30", label: "30 days" },
  { value: "90", label: "90 days" },
  { value: "365", label: "1 year" },
  { value: "never", label: "No expiry" },
];

const when = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString() : null);

function CreateForm({ onCreated, onCancel }: { onCreated: (k: CreatedApiKey) => void; onCancel: () => void }) {
  const [name, setName] = useState("");
  const [scope, setScope] = useState<"read" | "write">("read");
  const [expiry, setExpiry] = useState("90");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function create(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const created = await api<CreatedApiKey>("/account/api-keys", {
        method: "POST", body: JSON.stringify({ name, scope, expiresInDays: expiry === "never" ? null : Number(expiry) }),
      });
      onCreated(created);
    } catch (ex) {
      setError(ex instanceof ApiError ? ex : new ApiError(0, "Something went wrong."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="space-y-4 rounded-lg border p-4" onSubmit={create} noValidate aria-label="New API key">
      <div className="grid gap-4 sm:grid-cols-2">
        <div className="space-y-2">
          <Label htmlFor="api-key-name">Name</Label>
          <Input id="api-key-name" value={name} placeholder="Nightly export" onChange={(e) => setName(e.target.value)} aria-invalid={!!fieldError(error, "name")} />
          {fieldError(error, "name") && <p className="text-sm text-destructive">{fieldError(error, "name")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="api-key-expiry">Expires</Label>
          <Select items={EXPIRY} value={expiry} onValueChange={(v) => { if (v) setExpiry(v); }}>
            <SelectTrigger id="api-key-expiry" className="w-full"><SelectValue /></SelectTrigger>
            <SelectContent>{EXPIRY.map((x) => <SelectItem key={x.value} value={x.value}>{x.label}</SelectItem>)}</SelectContent>
          </Select>
        </div>
        <div className="space-y-2 sm:col-span-2">
          <Label id="api-key-scope-label">Access</Label>
          <ToggleGroup aria-labelledby="api-key-scope-label" variant="outline" size="sm" spacing={0} value={[scope]}
                       onValueChange={(v: string[]) => v[0] && setScope(v[0] as "read" | "write")}>
            <ToggleGroupItem value="read" className="px-3">Read only</ToggleGroupItem>
            <ToggleGroupItem value="write" className="px-3">Read and write</ToggleGroupItem>
          </ToggleGroup>
          <p className="text-xs text-muted-foreground">
            {scope === "read"
              ? "Reads and exports what you can see. It cannot change anything."
              : "Also creates and changes incidents, investigations and settings in your projects, as you."}
          </p>
        </div>
      </div>
      {error && Object.keys(error.fieldErrors).length === 0 && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
      <div className="flex gap-2">
        <Button type="submit" disabled={busy}><KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />{busy ? "Creating…" : "Create key"}</Button>
        <Button type="button" variant="outline" disabled={busy} onClick={onCancel}>Cancel</Button>
      </div>
    </form>
  );
}

/**
 * Personal API keys for scripts. A key acts as you, in your projects; it never reaches account, sign-in or
 * administration pages. Shown once when created.
 */
export function ApiKeysCard() {
  const [version, setVersion] = useState(0);
  const keys = useApi<ApiKey[]>("/account/api-keys", version);
  const [creating, setCreating] = useState(false);
  const [created, setCreated] = useState<CreatedApiKey | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function revoke(id: string) {
    setError(null);
    try {
      await api(`/account/api-keys/${id}`, { method: "DELETE" });
      if (created?.key.id === id) setCreated(null);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setVersion((v) => v + 1);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>API keys</CardTitle>
        <CardDescription>
          For scripts and exports: send the key as <code>Authorization: Bearer &lt;key&gt;</code>. It acts as you in your projects, and
          cannot reach sign-in, account or administration pages.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {created && (
          <Alert role="status">
            <AlertDescription className="space-y-2">
              <p>Copy the key for <strong>{created.key.name}</strong> now. It is not shown again.</p>
              <CopyLink label="New API key" link={created.token} />
            </AlertDescription>
          </Alert>
        )}
        {keys.loading && !keys.data && <LoadingBlock rows={1} />}
        {keys.error && <ErrorBlock message={keys.error} onRetry={keys.reload} />}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
        {keys.data && keys.data.length === 0 && !creating && <p className="text-muted-foreground">No API keys.</p>}
        {keys.data && keys.data.length > 0 && (
          <ul aria-label="API keys" className="divide-y rounded-lg border">
            {keys.data.map((k) => (
              <li key={k.id} className="flex flex-wrap items-center gap-2 px-3 py-2">
                <span className="font-medium">{k.name}</span>
                <code className="text-xs text-muted-foreground">hok_{k.prefix}…</code>
                <Badge variant="outline">{k.scope === "write" ? "Read and write" : "Read only"}</Badge>
                <span className="text-xs text-muted-foreground">
                  Created {when(k.createdAt)} · {k.lastUsedAt ? `last used ${when(k.lastUsedAt)}` : "never used"} ·{" "}
                  {k.expiresAt ? `expires ${when(k.expiresAt)}` : "no expiry"}
                </span>
                <ConfirmButton variant="ghost" size="sm" className="ml-auto" title={`Revoke ${k.name}?`}
                               description="Scripts using this key stop working at once. This cannot be undone."
                               confirmLabel="Revoke" confirmIcon={<Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                               onConfirm={() => void revoke(k.id)}>
                  <Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />Revoke<span className="sr-only"> {k.name}</span>
                </ConfirmButton>
              </li>
            ))}
          </ul>
        )}
        {creating ? (
          <CreateForm onCancel={() => setCreating(false)} onCreated={(k) => { setCreated(k); setCreating(false); setVersion((v) => v + 1); }} />
        ) : (
          <Button variant="outline" onClick={() => { setCreated(null); setCreating(true); }}>
            <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />Create an API key
          </Button>
        )}
      </CardContent>
    </Card>
  );
}
