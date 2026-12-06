"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { Compass, LogIn } from "lucide-react";
import { AuthLayout, OrRule } from "@/components/auth-layout";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { api } from "@/lib/api";
import type { AppConfig, SetupStatus } from "@/lib/types";
import { useApi } from "@/lib/use-api";

/**
 * Where to go after signing in: the page the user was on when the session ended (?next=), if it is a path on this site.
 * Anything else, such as another host or a protocol-relative "//host", goes to the overview, so the link cannot be
 * used to send someone elsewhere.
 */
function returnPath(search: string): string {
  const next = new URLSearchParams(search).get("next");
  if (!next || !next.startsWith("/") || next.startsWith("//") || next.startsWith("/\\") || next.startsWith("/login")) return "/";
  return next;
}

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
      router.push(returnPath(window.location.search));
      router.refresh();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Sign in failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <AuthLayout
      title="Incidents, with evidence."
      subtitle="Sign in to HauntOps."
      aside={
        setup.data?.status === "open" && (
          <>
            First run?{" "}
            <Link href="/setup" className="font-medium text-foreground underline-offset-4 hover:underline">Create the administrator account</Link>
          </>
        )
      }
    >
      <div className="space-y-6">
        {config.data?.demoMode && (
          <div className="space-y-2">
            <Button variant="outline" size="lg" className="h-9 w-full" disabled={busy} onClick={() => void submit("/auth/demo-login")}>
              <Compass aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Explore the demo
            </Button>
            <p className="text-xs text-muted-foreground">
              The demo account holds <strong className="font-semibold text-foreground">DEMO DATA</strong> only and needs no password.
            </p>
          </div>
        )}
        {config.data?.demoMode && <OrRule />}

        <form
          className="space-y-4"
          onSubmit={(e) => {
            e.preventDefault();
            void submit("/auth/login", { email, password });
          }}
        >
          <div className="space-y-2">
            <Label htmlFor="email">Email</Label>
            <Input id="email" type="email" autoComplete="username" placeholder="name@company.com" required className="h-9" value={email} onChange={(e) => setEmail(e.target.value)} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="password">Password</Label>
            <Input id="password" type="password" autoComplete="current-password" required className="h-9" value={password} onChange={(e) => setPassword(e.target.value)} />
          </div>
          {error && (
            <Alert variant="destructive" role="alert">
              <AlertDescription>{error}</AlertDescription>
            </Alert>
          )}
          <Button type="submit" size="lg" className="h-9 w-full" disabled={busy || !email || !password}>
            <LogIn aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Signing in…" : "Sign in"}
          </Button>
        </form>

        {config.error && <p className="text-xs text-destructive">Could not reach the API: {config.error}</p>}
        <p className="text-xs leading-5 text-muted-foreground">
          Self-hosted. Accounts are local to this installation; administrators create them in Settings.
        </p>
      </div>
    </AuthLayout>
  );
}
