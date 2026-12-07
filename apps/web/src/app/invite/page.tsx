"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { UserPlus } from "lucide-react";
import { AuthLayout } from "@/components/auth-layout";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import { useLinkToken } from "@/lib/link-token";

export default function InvitePage() {
  const router = useRouter();
  const token = useLinkToken();
  const [invited, setInvited] = useState<{ email: string } | null | undefined>(undefined);
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (token === undefined) return;
    if (token === null) {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setInvited(null);
      return;
    }
    api<{ email: string }>("/invitations/preview", { method: "POST", body: JSON.stringify({ token }) })
      .then(setInvited)
      .catch(() => setInvited(null));
  }, [token]);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api("/invitations/accept", { method: "POST", body: JSON.stringify({ token, displayName, password }) });
      router.push("/");
      router.refresh();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the account."));
    } finally {
      setBusy(false);
    }
  }

  const signIn = <Link href="/login" className="font-medium text-foreground underline-offset-4 hover:underline">Sign in</Link>;

  if (invited === null) {
    return (
      <AuthLayout title="Join HauntOps." subtitle="This invitation is not valid." aside={signIn}>
        <p className="text-sm text-muted-foreground">It may have been used, revoked or be older than 7 days. Ask the person who invited you for a new one.</p>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout title="Join HauntOps." subtitle="Choose your name and password." aside={signIn}>
      <form className="space-y-4" onSubmit={submit} noValidate>
        <div className="space-y-2">
          <Label htmlFor="invite-email">Email</Label>
          <Input id="invite-email" className="h-9" value={invited?.email ?? ""} readOnly disabled />
        </div>
        <div className="space-y-2">
          <Label htmlFor="invite-name">Your name</Label>
          <Input id="invite-name" autoComplete="name" className="h-9" value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
          {fieldError(error, "displayName") && <p className="text-sm text-destructive">{fieldError(error, "displayName")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="invite-password">Password (at least 12 characters)</Label>
          <Input id="invite-password" type="password" autoComplete="new-password" className="h-9" value={password} onChange={(e) => setPassword(e.target.value)} />
          {fieldError(error, "password") && <p className="text-sm text-destructive">{fieldError(error, "password")}</p>}
        </div>
        {error && Object.keys(error.fieldErrors).length === 0 && (
          <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
        )}
        <Button type="submit" size="lg" className="h-9 w-full" disabled={busy || !invited}>
          <UserPlus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy ? "Creating your account…" : "Create account"}
        </Button>
      </form>
    </AuthLayout>
  );
}
