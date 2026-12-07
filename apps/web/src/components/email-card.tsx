"use client";

import { useState } from "react";
import { Mail } from "lucide-react";
import { ME_CHANGED } from "@/components/app-shell";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { User } from "@/lib/types";

/** Change the account email. With email set up, the new address confirms by link; otherwise it changes at once. */
export function EmailCard({ user, onChanged }: { user: User; onChanged: () => void }) {
  const [newEmail, setNewEmail] = useState("");
  const [password, setPassword] = useState("");
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  if (user.origin === "Demo" || !user.hasPassword) return null;

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const result = await api<{ pending?: boolean; email?: string }>("/auth/email",
        { method: "POST", body: JSON.stringify({ newEmail, currentPassword: password }) });
      setMessage(result?.pending
        ? `Open the link we sent to ${newEmail} to finish. Your email stays ${user.email} until then.`
        : `Your account now uses ${newEmail}.`);
      setNewEmail("");
      setPassword("");
      onChanged();
      window.dispatchEvent(new Event(ME_CHANGED));
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change the email."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Email</CardTitle></CardHeader>
      <CardContent className="text-sm">
        <form className="max-w-sm space-y-3" onSubmit={submit} noValidate>
          <div className="space-y-2">
            <Label htmlFor="new-email">New email</Label>
            <Input id="new-email" type="email" autoComplete="email" value={newEmail} onChange={(e) => setNewEmail(e.target.value)} />
            {fieldError(error, "newEmail") && <p className="text-destructive">{fieldError(error, "newEmail")}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="email-password">Your password, to confirm</Label>
            <Input id="email-password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} />
            {fieldError(error, "currentPassword") && <p className="text-destructive">{fieldError(error, "currentPassword")}</p>}
          </div>
          {error && Object.keys(error.fieldErrors).length === 0 && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
          {message && <p role="status">{message}</p>}
          <Button type="submit" variant="outline" disabled={busy || !newEmail || !password}>
            <Mail aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Saving…" : "Change email"}
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
