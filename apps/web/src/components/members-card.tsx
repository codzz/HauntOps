"use client";

import { avatarTone, initials } from "@/lib/initials";
import { cn } from "@/lib/utils";
import { Hint } from "@/components/ui/tooltip";
import { useState } from "react";
import { LogOut, UserMinus, UserPlus } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Separator } from "@/components/ui/separator";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Member, ProjectRole } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const roleItems: { value: ProjectRole; label: string }[] = [
  { value: "Member", label: "Member" },
  { value: "Owner", label: "Owner" },
];


/** Project members as a compact list for the properties rail, with an owner-only add form underneath. */
export function MembersCard({ projectId, myRole, myUserId }: { projectId: string; myRole: ProjectRole | null; myUserId: string | null }) {
  const members = useApi<Member[]>(`/projects/${projectId}/members`);
  const [email, setEmail] = useState("");
  const [role, setRole] = useState<ProjectRole>("Member");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const isOwner = myRole === "Owner";

  async function add(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/projects/${projectId}/members`, { method: "POST", body: JSON.stringify({ email, role }) });
      setEmail("");
      members.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not add the member."));
    } finally {
      setBusy(false);
    }
  }

  async function changeRole(userId: string, newRole: ProjectRole) {
    setError(null);
    try {
      await api(`/projects/${projectId}/members/${userId}`, { method: "PATCH", body: JSON.stringify({ role: newRole }) });
      members.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change the role."));
    }
  }

  async function remove(userId: string) {
    setError(null);
    try {
      await api(`/projects/${projectId}/members/${userId}`, { method: "DELETE" });
      members.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not remove the member."));
    }
  }

  return (
    <section aria-labelledby="members-heading" className="space-y-3 rounded-card border bg-card px-5 py-4">
      <h2 id="members-heading" className="flex items-center justify-between text-base font-bold tracking-[-0.01em]">
        Members
        {members.data && <span className="text-xs font-normal tabular-nums text-muted-foreground">{members.data.length}</span>}
      </h2>
      {members.loading && !members.data && <LoadingBlock rows={1} />}
      {members.error && <ErrorBlock message={members.error} onRetry={members.reload} />}
      {members.data && members.data.length === 0 && <p className="text-muted-foreground">No members yet.</p>}
      {members.data && members.data.length > 0 && (
        <ul aria-label="Project members" className="-mx-1 space-y-0.5">
          {members.data.map((m) => (
            <li key={m.userId} className="flex items-start gap-2.5 rounded-md px-1 py-1.5 hover:bg-muted/60">
              <span aria-hidden className={cn("mt-0.5 grid size-7 shrink-0 place-items-center rounded-full text-[11px] font-semibold", avatarTone(m.userId))}>
                {initials(m.displayName)}
              </span>
              <span className="min-w-0 flex-1 space-y-0.5">
                <span className="flex items-center gap-1.5">
                  <span className="truncate font-medium">{m.displayName}</span>
                  {m.userId === myUserId && <span className="shrink-0 text-xs text-muted-foreground">(you)</span>}
                </span>
                <Hint label={m.email}><span tabIndex={0} className="block truncate rounded-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50 text-xs text-muted-foreground">{m.email}</span></Hint>
                <span className="flex flex-wrap items-center gap-1.5 pt-0.5">
                  <span className="rounded border px-1.5 text-xs leading-5">{m.role}</span>
                  <OriginBadge origin={m.origin} />
                  {isOwner && (
                    <button type="button" className="text-xs text-muted-foreground underline-offset-2 hover:text-foreground hover:underline"
                            aria-label={`${m.role === "Owner" ? "Make member" : "Make owner"}: ${m.displayName}`}
                            onClick={() => void changeRole(m.userId, m.role === "Owner" ? "Member" : "Owner")}>
                      {m.role === "Owner" ? "Make member" : "Make owner"}
                    </button>
                  )}
                </span>
              </span>
              {m.userId === myUserId ? (
                <ConfirmButton variant="ghost" size="xs" className="shrink-0"
                               title="Leave this project?"
                               description="You lose access to this project and its incidents. An owner has to add you again to undo this."
                               confirmLabel="Leave"
                               confirmIcon={<LogOut aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                               onConfirm={() => void remove(m.userId)}>
                  <LogOut aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Leave
                </ConfirmButton>
              ) : isOwner && (
                <ConfirmButton variant="ghost" size="xs" className="shrink-0"
                               title={`Remove ${m.displayName}?`}
                               description={`${m.displayName} loses access to this project and its incidents. Their account stays. You can add them again later.`}
                               confirmLabel="Remove"
                               confirmIcon={<UserMinus aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                               onConfirm={() => void remove(m.userId)}>
                  <UserMinus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Remove
                </ConfirmButton>
              )}
            </li>
          ))}
        </ul>
      )}
      {isOwner && (
        <>
          <Separator />
          <form className="space-y-2.5" onSubmit={add} noValidate>
            <div className="space-y-1.5">
              <Label htmlFor="member-email">Add a member by email</Label>
              <Input id="member-email" type="email" placeholder="name@company.com" value={email} onChange={(e) => setEmail(e.target.value)} aria-invalid={!!fieldError(error, "email")} />
            </div>
            <div className="flex items-end gap-2">
              <div className="flex-1 space-y-1.5">
                <Label htmlFor="member-role">Role</Label>
                <Select items={roleItems} value={role} onValueChange={(v) => { if (v) setRole(v); }}>
                  <SelectTrigger id="member-role">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {roleItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
                  </SelectContent>
                </Select>
              </div>
              <Button type="submit" disabled={busy || !email}>
                <UserPlus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                {busy ? "Adding…" : "Add"}
              </Button>
            </div>
            <p className="text-xs text-muted-foreground">Accounts are created by an administrator in Settings.</p>
          </form>
        </>
      )}
      {error && (
        <Alert variant="destructive" role="alert"><AlertDescription>{fieldError(error, "email") ?? error.message}</AlertDescription></Alert>
      )}
    </section>
  );
}
