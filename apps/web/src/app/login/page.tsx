"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { api } from "@/lib/api";
import type { AppConfig, SetupStatus } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function LoginPage() {
  const router = useRouter();
  const config = useApi<AppConfig>("/config");
  const setup = useApi<SetupStatus>("/setup/status");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(path: string, body?: unknown) {
    setBusy(true);
    setError(null);
    try {
      await api(path, { method: "POST", body: body ? JSON.stringify(body) : undefined });
      router.push("/");
      router.refresh();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Sign in failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex min-h-screen items-center justify-center bg-slate-950 p-6">
      <div className="w-full max-w-sm space-y-6 rounded-xl bg-background p-8 shadow-xl">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight">👻 HauntOps</h1>
          <p className="mt-1 text-sm text-muted-foreground">When production breaks, AI hunts down the ghost.</p>
        </div>

        <form
          className="space-y-4"
          onSubmit={(e) => {
            e.preventDefault();
            void submit("/auth/login", { email, password });
          }}
        >
          <div className="space-y-2">
            <Label htmlFor="email">Email</Label>
            <Input id="email" type="email" autoComplete="username" required value={email} onChange={(e) => setEmail(e.target.value)} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="password">Password</Label>
            <Input id="password" type="password" autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.target.value)} />
          </div>
          {error && (
            <Alert variant="destructive" role="alert">
              <AlertDescription>{error}</AlertDescription>
            </Alert>
          )}
          <Button type="submit" className="w-full" disabled={busy}>
            {busy ? "Signing in…" : "Sign in"}
          </Button>
        </form>

        {setup.data?.status === "open" && (
          <p className="border-t pt-4 text-sm">
            First run? <Link href="/setup" className="font-medium underline underline-offset-2">Create the administrator account</Link>
          </p>
        )}

        {config.data?.demoMode && (
          <div className="space-y-2 border-t pt-4">
            <p className="text-sm text-muted-foreground">
              This is the demo profile. The demo account holds <strong>DEMO DATA</strong> only.
            </p>
            <Button variant="outline" className="w-full" disabled={busy} onClick={() => void submit("/auth/demo-login")}>
              Explore the demo
            </Button>
          </div>
        )}
        {config.error && <p className="text-xs text-destructive">Could not reach the API: {config.error}</p>}
      </div>
    </div>
  );
}
