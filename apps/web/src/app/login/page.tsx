"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { Compass, KeyRound, LogIn, ShieldCheck } from "lucide-react";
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
  // Browsers drop tabs and newlines from URLs ("/<tab>/host" would become "//host"), so control characters are refused,
  // and the result must still resolve to this origin.
  if (!next || /[\u0000-\u001f\u007f]/.test(next) || !next.startsWith("/") || next.startsWith("//") || next.startsWith("/\\")) return "/";
  // The checks run again on the normalised path: dot segments turn "/.//host" into "//host", another site.
  const url = new URL(next, window.location.origin);
  const path = url.pathname;
  if (url.origin !== window.location.origin || path.startsWith("//") || path.startsWith("/\\") || path.startsWith("/login")) return "/";
  return path + url.search + url.hash;
}

/** Why single sign-on sent the person back (?sso=), in words. */
const ssoReasons: Record<string, string> = {
  no_account: "There is no HauntOps account for you yet. Ask an administrator to invite you.",
  email_not_verified: "Your identity provider has not verified your email, so it cannot be matched to a HauntOps account.",
  domain_not_allowed: "Accounts from your email domain are not created automatically here. Ask an administrator to invite you.",
  disabled: "This account is disabled. Ask an administrator to enable it.",
  no_email: "Your identity provider did not share an email address. Ask your administrator to add the email scope.",
  failed: "Single sign-on did not complete. Try again.",
};

export default function LoginPage() {
  const router = useRouter();
  const config = useApi<AppConfig>("/config");
  const setup = useApi<SetupStatus>("/setup/status");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [secondStep, setSecondStep] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    const reason = new URLSearchParams(window.location.search).get("sso");
    // eslint-disable-next-line react-hooks/set-state-in-effect
    if (reason) setError(ssoReasons[reason] ?? ssoReasons.failed);
  }, []);

  function done() {
    router.push(returnPath(window.location.search));
    router.refresh();
  }

  async function submit(path: string, body?: unknown) {
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ mfaRequired?: boolean }>(path, { method: "POST", body: body ? JSON.stringify(body) : undefined });
      if (result?.mfaRequired) {
        setSecondStep(true);
        setPassword("");
        return;
      }
      done();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Sign in failed.");
    } finally {
      setBusy(false);
    }
  }

  function startSso() {
    const next = returnPath(window.location.search);
    // A full navigation on purpose: the API answers with a redirect to the identity provider, which is not a Next.js page.
    // eslint-disable-next-line @next/next/no-location-assign-relative-destination
    window.location.href = `/api/v1/auth/oidc/start${next === "/" ? "" : `?next=${encodeURIComponent(next)}`}`;
  }

  if (secondStep) {
    return (
      <AuthLayout title="Two-step sign-in." subtitle="Enter the code from your authenticator app.">
        <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); void submit("/auth/login/mfa", { code }); }}>
          <div className="space-y-2">
            <Label htmlFor="code">Code</Label>
            <Input id="code" inputMode="numeric" autoComplete="one-time-code" autoFocus required className="h-9" value={code}
                   onChange={(e) => setCode(e.target.value)} />
            <p className="text-xs text-muted-foreground">Lost your device? Enter one of your recovery codes instead.</p>
          </div>
          {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
          <Button type="submit" size="lg" className="h-9 w-full" disabled={busy || !code}>
            <ShieldCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Checking…" : "Continue"}
          </Button>
          <Button type="button" variant="ghost" className="w-full" onClick={() => { setSecondStep(false); setCode(""); setError(null); }}>
            Use another account
          </Button>
        </form>
      </AuthLayout>
    );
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
        {config.data?.oidc?.enabled && (
          <Button variant="outline" size="lg" className="h-9 w-full" disabled={busy} onClick={startSso}>
            <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Sign in with {config.data.oidc.displayName}
          </Button>
        )}
        {(config.data?.demoMode || config.data?.oidc?.enabled) && <OrRule />}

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
            <div className="flex items-baseline justify-between">
              <Label htmlFor="password">Password</Label>
              <Link href="/forgot-password" className="text-xs text-muted-foreground underline-offset-4 hover:text-foreground hover:underline">Forgot password?</Link>
            </div>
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
          Self-hosted. Accounts are local to this installation; administrators invite people or create accounts in Settings.
        </p>
      </div>
    </AuthLayout>
  );
}
