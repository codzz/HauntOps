"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { LogIn, UserPlus } from "lucide-react";
import { AuthLayout } from "@/components/auth-layout";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { SetupStatus } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function SetupPage() {
  const router = useRouter();
  const status = useApi<SetupStatus>("/setup/status");
  const [token, setToken] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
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
      await api("/setup", { method: "POST", body: JSON.stringify({ token, displayName, email, password }) });
      router.push("/");
      router.refresh();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Setup failed."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);

  return (
    <AuthLayout
      title="Set up HauntOps."
      subtitle="Create the first administrator."
      aside={<>Have an account? <Link href="/login" className="font-medium text-foreground underline-offset-4 hover:underline">Sign in</Link></>}
    >
      <div className="space-y-6">

        {status.loading && <LoadingBlock rows={2} />}
        {status.error && <ErrorBlock message={status.error} onRetry={status.reload} />}

        {status.data?.status === "complete" && (
          <div className="space-y-3 text-sm">
            <p>Setup is complete. An administrator already exists.</p>
            <Link href="/login" data-slot="button" className={buttonVariants()}>
              <LogIn aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Go to sign in
            </Link>
          </div>
        )}

        {status.data?.status === "disabled" && (
          <Alert>
            <AlertDescription>
              Setup is disabled. Set <code>HAUNTOPS_SETUP_TOKEN</code> in <code>.env</code> to a long random value, restart
              the API (<code>docker compose up -d</code>), and reload this page.
            </AlertDescription>
          </Alert>
        )}

        {status.data?.status === "open" && (
          <form className="space-y-4" onSubmit={submit} noValidate>
            <div className="space-y-2">
              <Label htmlFor="token">Setup token</Label>
              <Input id="token" type="password" autoComplete="off" value={token} onChange={(e) => setToken(e.target.value)} />
              <p className="text-xs text-muted-foreground">The value of HAUNTOPS_SETUP_TOKEN in your .env file. It proves you operate this installation.</p>
            </div>
            <div className="space-y-2">
              <Label htmlFor="displayName">Your name</Label>
              <Input id="displayName" value={displayName} onChange={(e) => setDisplayName(e.target.value)} aria-invalid={!!field("displayName")} />
              {field("displayName") && <p className="text-sm text-destructive">{field("displayName")}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="email">Email</Label>
              <Input id="email" type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} aria-invalid={!!field("email")} />
              {field("email") && <p className="text-sm text-destructive">{field("email")}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="password">Password (at least 12 characters)</Label>
              <Input id="password" type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} aria-invalid={!!field("password")} />
              {field("password") && <p className="text-sm text-destructive">{field("password")}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="confirm">Confirm password</Label>
              <Input id="confirm" type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} aria-invalid={!!field("confirm")} />
              {field("confirm") && <p className="text-sm text-destructive">{field("confirm")}</p>}
            </div>
            {error && Object.keys(error.fieldErrors).length === 0 && (
              <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
            )}
            <Button type="submit" size="lg" className="h-9 w-full" disabled={busy}>
              <UserPlus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy ? "Creating…" : "Create administrator"}
            </Button>
          </form>
        )}
      </div>
    </AuthLayout>
  );
}
