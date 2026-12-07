"use client";

import Link from "next/link";
import { useState } from "react";
import { KeyRound } from "lucide-react";
import { AuthLayout } from "@/components/auth-layout";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import { useLinkToken } from "@/lib/link-token";

export default function ResetPasswordPage() {
  const token = useLinkToken();
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    if (password !== confirm) {
      setError(new ApiError(400, "Please correct the highlighted fields.", { confirm: ["The passwords do not match."] }));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api("/auth/reset-password", { method: "POST", body: JSON.stringify({ token, password }) });
      setDone(true);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not set the password."));
    } finally {
      setBusy(false);
    }
  }

  const signIn = <Link href="/login" className="font-medium text-foreground underline-offset-4 hover:underline">Sign in</Link>;

  if (token === null) {
    return (
      <AuthLayout title="Choose a new password." subtitle="This link is incomplete." aside={signIn}>
        <p className="text-sm text-muted-foreground">Open the whole link from the email, or <Link href="/forgot-password" className="underline">ask for a new one</Link>.</p>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout title="Choose a new password." subtitle="Every other session ends." aside={signIn}>
      {done ? (
        <p role="status" className="text-sm">Your password is changed. <Link href="/login" className="font-medium underline">Sign in</Link> with it.</p>
      ) : (
        <form className="space-y-4" onSubmit={submit} noValidate>
          <div className="space-y-2">
            <Label htmlFor="new-password">New password (at least 12 characters)</Label>
            <Input id="new-password" type="password" autoComplete="new-password" className="h-9" value={password} onChange={(e) => setPassword(e.target.value)} />
            {fieldError(error, "password") && <p className="text-sm text-destructive">{fieldError(error, "password")}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="confirm-password">Confirm new password</Label>
            <Input id="confirm-password" type="password" autoComplete="new-password" className="h-9" value={confirm} onChange={(e) => setConfirm(e.target.value)} />
            {fieldError(error, "confirm") && <p className="text-sm text-destructive">{fieldError(error, "confirm")}</p>}
          </div>
          {error && Object.keys(error.fieldErrors).length === 0 && (
            <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
          )}
          <Button type="submit" size="lg" className="h-9 w-full" disabled={busy || !token || !password}>
            <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Saving…" : "Set password"}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}
