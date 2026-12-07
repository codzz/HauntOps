"use client";

import Link from "next/link";
import { useState } from "react";
import { Mail } from "lucide-react";
import { AuthLayout } from "@/components/auth-layout";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api } from "@/lib/api";
import type { AppConfig } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function ForgotPasswordPage() {
  const config = useApi<AppConfig>("/config");
  const [email, setEmail] = useState("");
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api("/auth/forgot-password", { method: "POST", body: JSON.stringify({ email }) });
      setSent(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Could not send the email.");
    } finally {
      setBusy(false);
    }
  }

  const back = <Link href="/login" className="font-medium text-foreground underline-offset-4 hover:underline">Back to sign in</Link>;

  if (config.data && !config.data.emailEnabled) {
    return (
      <AuthLayout title="Forgot your password?" subtitle="Ask an administrator." aside={back}>
        <p className="text-sm leading-6 text-muted-foreground">
          This installation does not send email. An administrator can give you a reset link or a temporary password from Settings → Users.
        </p>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout title="Forgot your password?" subtitle="We will email you a link." aside={back}>
      {sent ? (
        <p role="status" className="text-sm leading-6">
          If <strong className="font-semibold">{email}</strong> has an account, a link to choose a new password is on its way. It works for an hour.
        </p>
      ) : (
        <form className="space-y-4" onSubmit={submit}>
          <div className="space-y-2">
            <Label htmlFor="email">Email</Label>
            <Input id="email" type="email" autoComplete="username" required className="h-9" value={email} onChange={(e) => setEmail(e.target.value)} />
          </div>
          {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
          <Button type="submit" size="lg" className="h-9 w-full" disabled={busy || !email}>
            <Mail aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Sending…" : "Email me a link"}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}
