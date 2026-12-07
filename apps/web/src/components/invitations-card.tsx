"use client";

import { useState } from "react";
import { Send, X } from "lucide-react";
import { CopyLink } from "@/components/copy-link";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Invitation } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const date = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric" });

/** Administrators invite people by email; the link is also shown, to pass on when email is not set up. */
export function InvitationsCard({ emailEnabled }: { emailEnabled: boolean }) {
  const pending = useApi<Invitation[]>("/users/invitations");
  const [email, setEmail] = useState("");
  const [isAdmin, setIsAdmin] = useState(false);
  const [created, setCreated] = useState<Invitation | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function invite(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setCreated(null);
    try {
      setCreated(await api<Invitation>("/users/invitations", { method: "POST", body: JSON.stringify({ email, isAdmin }) }));
      setEmail("");
      setIsAdmin(false);
      pending.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the invitation."));
    } finally {
      setBusy(false);
    }
  }

  async function revoke(id: string) {
    try {
      await api(`/users/invitations/${id}`, { method: "DELETE" });
      pending.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not revoke the invitation."));
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Invitations</CardTitle></CardHeader>
      <CardContent className="space-y-4 text-sm">
        <form className="flex max-w-xl flex-wrap items-end gap-3" onSubmit={invite} noValidate>
          <div className="min-w-56 flex-1 space-y-2">
            <Label htmlFor="invite-email">Email to invite</Label>
            <Input id="invite-email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
          </div>
          <label className="flex items-center gap-2 pb-2">
            <Checkbox checked={isAdmin} onCheckedChange={(v) => setIsAdmin(v)} />
            Administrator
          </label>
          <Button type="submit" disabled={busy || !email}>
            <Send aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Inviting…" : "Invite"}
          </Button>
          {fieldError(error, "email") && <p className="w-full text-destructive">{fieldError(error, "email")}</p>}
        </form>
        {error && Object.keys(error.fieldErrors).length === 0 && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
        {created && (
          <div role="status" className="space-y-2">
            <p>
              {created.emailed ? `Invitation emailed to ${created.email}.` : `Invitation for ${created.email} created.`}{" "}
              {created.link ? "You can also pass on this link privately. It works once, for 7 days." : "Set HAUNTOPS_PUBLIC_URL to get a link to pass on."}
            </p>
            {created.link && <CopyLink label="Invitation link" link={created.link} />}
          </div>
        )}
        {!emailEnabled && <p className="text-xs text-muted-foreground">This installation does not send email: pass the link on yourself.</p>}

        {pending.loading && <LoadingBlock rows={1} />}
        {pending.error && <ErrorBlock message={pending.error} onRetry={pending.reload} />}
        {pending.data && pending.data.length > 0 && (
          <ul aria-label="Pending invitations" className="divide-y rounded-md border">
            {pending.data.map((i) => (
              <li key={i.id} className="flex items-center justify-between gap-3 px-3 py-2">
                <span>
                  {i.email}
                  <span className="text-muted-foreground">
                    {i.isAdmin ? " · administrator" : ""}{i.projectName ? ` · ${i.projectName}` : ""} · until {date.format(new Date(i.expiresAt))}
                  </span>
                </span>
                <Button variant="ghost" size="sm" aria-label={`Revoke the invitation for ${i.email}`} onClick={() => void revoke(i.id)}>
                  <X aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Revoke
                </Button>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
