"use client";

import { useEffect, useState } from "react";
import QRCode from "qrcode";
import { ShieldCheck, ShieldOff } from "lucide-react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { User } from "@/lib/types";

interface Setup { secret: string; otpauthUri: string }

/** Recovery codes, shown once after turning two-step sign-in on or replacing them. */
function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  return (
    <div className="space-y-3">
      <p>
        Keep these recovery codes somewhere safe, such as a password manager. Each one signs you in once if you lose your device.
        They are not shown again.
      </p>
      <ul aria-label="Recovery codes" className="grid max-w-sm grid-cols-2 gap-x-6 gap-y-1 rounded-md border bg-muted/40 p-3 font-mono text-[13px]">
        {codes.map((c) => <li key={c}>{c}</li>)}
      </ul>
      <Button variant="outline" onClick={onDone}>I have saved them</Button>
    </div>
  );
}

/** Password and current code, asked before turning it off or replacing the recovery codes. */
function ConfirmForm({ label, icon, onSubmit, onCancel }: {
  label: string;
  icon: React.ReactNode;
  onSubmit: (password: string, code: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSubmit(password, code);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change two-step sign-in."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="max-w-sm space-y-3" onSubmit={submit} noValidate>
      <div className="space-y-2">
        <Label htmlFor="mfa-password">Password</Label>
        <Input id="mfa-password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} />
        {fieldError(error, "password") && <p className="text-destructive">{fieldError(error, "password")}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor="mfa-confirm-code">Code from your app, or a recovery code</Label>
        <Input id="mfa-confirm-code" inputMode="numeric" autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} />
        {fieldError(error, "code") && <p className="text-destructive">{fieldError(error, "code")}</p>}
      </div>
      {error && Object.keys(error.fieldErrors).length === 0 && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
      <div className="flex gap-2">
        <Button type="submit" disabled={busy || !password || !code}>{icon}{busy ? "Working…" : label}</Button>
        <Button type="button" variant="ghost" onClick={onCancel}>Cancel</Button>
      </div>
    </form>
  );
}

/** Two-step sign-in with an authenticator app, for accounts that sign in with a password. */
export function SecurityCard({ user, onChanged }: { user: User; onChanged: () => void }) {
  const [setup, setSetup] = useState<Setup | null>(null);
  const [qr, setQr] = useState<string | null>(null);
  const [code, setCode] = useState("");
  const [askPassword, setAskPassword] = useState(false);
  const [password, setPassword] = useState("");
  const [codes, setCodes] = useState<string[] | null>(null);
  const [mode, setMode] = useState<"idle" | "disable" | "replace">("idle");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!setup) return;
    let cancelled = false;
    QRCode.toDataURL(setup.otpauthUri, { margin: 1, width: 176 })
      .then((url) => { if (!cancelled) setQr(url); })
      .catch(() => { if (!cancelled) setQr(null); });
    return () => { cancelled = true; };
  }, [setup]);

  if (user.origin === "Demo" || !user.hasPassword) return null;

  async function start(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      setSetup(await api<Setup>("/auth/mfa/setup", { method: "POST", body: JSON.stringify({ password }) }));
      setAskPassword(false);
      setPassword("");
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not start the setup."));
    } finally {
      setBusy(false);
    }
  }

  async function enable(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await api<{ recoveryCodes: string[] }>("/auth/mfa/enable", { method: "POST", body: JSON.stringify({ code }) });
      setCodes(result.recoveryCodes);
      setSetup(null);
      setCode("");
      onChanged();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not turn on two-step sign-in."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Two-step sign-in</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm">
        {codes ? (
          <RecoveryCodes codes={codes} onDone={() => setCodes(null)} />
        ) : user.mfaEnabled ? (
          mode === "disable" ? (
            <ConfirmForm label="Turn off" icon={<ShieldOff aria-hidden data-icon="inline-start" strokeWidth={1.75} />} onCancel={() => setMode("idle")}
                         onSubmit={async (password, c) => {
                           await api("/auth/mfa/disable", { method: "POST", body: JSON.stringify({ password, code: c }) });
                           setMode("idle");
                           onChanged();
                         }} />
          ) : mode === "replace" ? (
            <ConfirmForm label="Make new codes" icon={<ShieldCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />} onCancel={() => setMode("idle")}
                         onSubmit={async (password, c) => {
                           const result = await api<{ recoveryCodes: string[] }>("/auth/mfa/recovery-codes", { method: "POST", body: JSON.stringify({ password, code: c }) });
                           setMode("idle");
                           setCodes(result.recoveryCodes);
                         }} />
          ) : (
            <>
              <p className="flex items-center gap-1.5">
                <ShieldCheck aria-hidden className="size-4 text-success" strokeWidth={1.75} />
                On. Signing in with your password also asks for a code from your authenticator app.
              </p>
              <div className="flex flex-wrap gap-2">
                <Button variant="outline" onClick={() => setMode("replace")}>New recovery codes</Button>
                <Button variant="outline" onClick={() => setMode("disable")}>Turn off</Button>
              </div>
            </>
          )
        ) : setup ? (
          <form className="space-y-3" onSubmit={enable} noValidate>
            <p>Scan this with an authenticator app (such as 1Password, Google Authenticator or Microsoft Authenticator), then enter the code it shows.</p>
            {qr && (
              // A data URL made in the browser from the secret above; nothing is fetched.
              // eslint-disable-next-line @next/next/no-img-element
              <img src={qr} alt="QR code for your authenticator app" width={176} height={176} className="rounded-md border bg-white" />
            )}
            <p className="text-muted-foreground">
              Or type this key: <code aria-label="Setup key" className="font-mono text-foreground">{setup.secret.match(/.{1,4}/g)?.join(" ")}</code>
            </p>
            <div className="max-w-48 space-y-2">
              <Label htmlFor="mfa-code">Code</Label>
              <Input id="mfa-code" inputMode="numeric" autoComplete="one-time-code" value={code} onChange={(e) => setCode(e.target.value)} />
              {fieldError(error, "code") && <p className="text-destructive">{fieldError(error, "code")}</p>}
            </div>
            {error && !fieldError(error, "code") && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
            <div className="flex gap-2">
              <Button type="submit" disabled={busy || !code}>
                <ShieldCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy ? "Checking…" : "Turn on"}
              </Button>
              <Button type="button" variant="ghost" onClick={() => { setSetup(null); setCode(""); setError(null); }}>Cancel</Button>
            </div>
          </form>
        ) : askPassword ? (
          <form className="max-w-sm space-y-3" onSubmit={start} noValidate>
            <div className="space-y-2">
              <Label htmlFor="mfa-setup-password">Your password, to start</Label>
              <Input id="mfa-setup-password" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} />
              {fieldError(error, "password") && <p className="text-destructive">{fieldError(error, "password")}</p>}
            </div>
            {error && !fieldError(error, "password") && <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>}
            <div className="flex gap-2">
              <Button type="submit" disabled={busy || !password}>
                <ShieldCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy ? "Starting…" : "Continue"}
              </Button>
              <Button type="button" variant="ghost" onClick={() => { setAskPassword(false); setPassword(""); setError(null); }}>Cancel</Button>
            </div>
          </form>
        ) : (
          <>
            <p className="text-muted-foreground">Off. Ask for a code from an authenticator app each time you sign in with your password.</p>
            <Button variant="outline" onClick={() => { setError(null); setAskPassword(true); }}>
              <ShieldCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Set up two-step sign-in
            </Button>
          </>
        )}
      </CardContent>
    </Card>
  );
}
