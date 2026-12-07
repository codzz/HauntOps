"use client";

import { useState } from "react";
import { Ellipsis, KeyRound } from "lucide-react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import {
  AlertDialog, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { AdminUser, ResetLink } from "@/lib/types";
import { CopyLink } from "@/components/copy-link";

/**
 * An administrator's actions on one user: the administrator role, disabling (which signs the user out everywhere) and
 * a temporary password for someone who forgot theirs. Administrators cannot use these on themselves.
 */
export function UserActions({ user, onChanged }: { user: AdminUser; onChanged: () => void }) {
  const [error, setError] = useState<string | null>(null);
  const [resetOpen, setResetOpen] = useState(false);
  const [password, setPassword] = useState("");
  const [resetError, setResetError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const [resetLink, setResetLink] = useState<ResetLink | null>(null);

  async function patch(body: Record<string, unknown>) {
    setError(null);
    try {
      await api(`/users/${user.id}`, { method: "PATCH", body: JSON.stringify(body) });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not change the user.");
    }
  }

  async function createResetLink() {
    setError(null);
    try {
      setResetLink(await api<ResetLink>(`/users/${user.id}/reset-link`, { method: "POST" }));
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not create a reset link.");
    }
  }

  async function resetMfa() {
    setError(null);
    try {
      await api(`/users/${user.id}/reset-mfa`, { method: "POST" });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not turn off two-step sign-in.");
    }
  }

  async function reset(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setResetError(null);
    try {
      await api(`/users/${user.id}/reset-password`, { method: "POST", body: JSON.stringify({ password }) });
      setResetOpen(false);
      setPassword("");
      onChanged();
    } catch (err) {
      setResetError(err instanceof ApiError ? err : new ApiError(0, "Could not set the password."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger render={<Button variant="ghost" size="icon" aria-label={`Actions for ${user.displayName}`} />}>
          <Ellipsis aria-hidden strokeWidth={1.75} />
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-56">
          <DropdownMenuItem onClick={() => void patch({ isAdmin: !user.isAdmin })}>
            {user.isAdmin ? "Remove administrator role" : "Make administrator"}
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => void patch({ disabled: !user.isDisabled })}>
            {user.isDisabled ? "Enable account" : "Disable account and sign out"}
          </DropdownMenuItem>
          {user.origin !== "Demo" && user.hasPassword && (
            <DropdownMenuItem onClick={() => void createResetLink()}>Create a password reset link</DropdownMenuItem>
          )}
          {user.origin !== "Demo" && (
            <DropdownMenuItem onClick={() => { setResetError(null); setResetOpen(true); }}>Set a temporary password</DropdownMenuItem>
          )}
          {user.mfaEnabled && (
            <DropdownMenuItem onClick={() => void resetMfa()}>Turn off two-step sign-in</DropdownMenuItem>
          )}
        </DropdownMenuContent>
      </DropdownMenu>
      {error && <p role="alert" className="mt-1 max-w-56 text-xs text-destructive">{error}</p>}
      <AlertDialog open={resetLink !== null} onOpenChange={(open) => { if (!open) setResetLink(null); }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Password reset link for {user.displayName}</AlertDialogTitle>
            <AlertDialogDescription>
              {resetLink?.emailed ? `Emailed to ${user.email}. ` : ""}
              {resetLink?.link
                ? "It works once, within an hour. Pass it on privately; it lets whoever opens it choose the password."
                : "Set HAUNTOPS_PUBLIC_URL to get a link to pass on."}
            </AlertDialogDescription>
          </AlertDialogHeader>
          {resetLink?.link && <CopyLink label="Reset link" link={resetLink.link} />}
          <AlertDialogFooter>
            <AlertDialogCancel type="button">Close</AlertDialogCancel>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <AlertDialog open={resetOpen} onOpenChange={setResetOpen}>
        <AlertDialogContent>
          <form onSubmit={reset} noValidate className="space-y-4">
            <AlertDialogHeader>
              <AlertDialogTitle>Temporary password for {user.displayName}</AlertDialogTitle>
              <AlertDialogDescription>
                Every session of {user.email} ends now. They sign in with this password and must choose their own straight away.
                Share it privately.
              </AlertDialogDescription>
            </AlertDialogHeader>
            <div className="space-y-2">
              <Label htmlFor={`reset-${user.id}`}>Temporary password (at least 12 characters)</Label>
              <Input id={`reset-${user.id}`} type="password" autoComplete="new-password" value={password}
                     onChange={(e) => setPassword(e.target.value)} aria-invalid={!!fieldError(resetError, "password")} />
              {fieldError(resetError, "password") && <p className="text-sm text-destructive">{fieldError(resetError, "password")}</p>}
            </div>
            {resetError && !fieldError(resetError, "password") && (
              <Alert variant="destructive" role="alert"><AlertDescription>{resetError.message}</AlertDescription></Alert>
            )}
            <AlertDialogFooter>
              <AlertDialogCancel type="button">Cancel</AlertDialogCancel>
              <Button type="submit" disabled={busy}>
                <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy ? "Setting…" : "Set password"}
              </Button>
            </AlertDialogFooter>
          </form>
        </AlertDialogContent>
      </AlertDialog>
    </>
  );
}
