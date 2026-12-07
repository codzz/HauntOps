"use client";

import Link from "next/link";
import { useEffect, useRef, useState } from "react";
import { AuthLayout } from "@/components/auth-layout";
import { ApiError, api } from "@/lib/api";
import { useLinkToken } from "@/lib/link-token";

/** Confirms a new email address from the link sent to it. Works signed out, on any device. */
export default function ConfirmEmailPage() {
  const token = useLinkToken();
  const [result, setResult] = useState<{ ok: true; email: string } | { ok: false; message: string } | null>(null);
  // A link works once; the development server runs effects twice.
  const sent = useRef(false);

  useEffect(() => {
    if (token === undefined || sent.current) return;
    sent.current = true;
    if (token === null) {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setResult({ ok: false, message: "This link is incomplete. Open the whole link from the email." });
      return;
    }
    api<{ email: string }>("/auth/email/confirm", { method: "POST", body: JSON.stringify({ token }) })
      .then((user) => setResult({ ok: true, email: user.email }))
      .catch((err) => setResult({ ok: false, message: err instanceof ApiError ? err.message : "Could not confirm the email." }));
  }, [token]);

  return (
    <AuthLayout title="Confirm your email." subtitle="One moment." aside={<Link href="/" className="font-medium text-foreground underline-offset-4 hover:underline">Open HauntOps</Link>}>
      <p role="status" className="text-sm leading-6">
        {result === null ? "Confirming…" : result.ok ? <>Your account now uses <strong className="font-semibold">{result.email}</strong>.</> : result.message}
      </p>
    </AuthLayout>
  );
}
