"use client";

import { useState } from "react";
import { OriginBadge } from "@/components/badges";
import { NativeSelect } from "@/components/native-select";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Member, ProjectRole } from "@/lib/types";
import { useApi } from "@/lib/use-api";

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
    <Card>
      <CardHeader>
        <CardTitle>Members</CardTitle>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        {members.loading && !members.data && <LoadingBlock rows={1} />}
        {members.error && <ErrorBlock message={members.error} onRetry={members.reload} />}
        {members.data && (
          <ul aria-label="Project members" className="divide-y rounded-lg border">
            {members.data.map((m) => (
              <li key={m.userId} className="flex flex-wrap items-center justify-between gap-2 p-3">
                <span>
                  <span className="font-medium">{m.displayName}</span>
                  <span className="text-muted-foreground"> · {m.email}</span>
                </span>
                <span className="flex items-center gap-2">
                  <OriginBadge origin={m.origin} />
                  <Badge variant="outline">{m.role}</Badge>
                  {(isOwner || m.userId === myUserId) && (
                    <Button variant="outline" size="sm" onClick={() => void remove(m.userId)}>
                      {m.userId === myUserId ? "Leave" : "Remove"}
                    </Button>
                  )}
                </span>
              </li>
            ))}
          </ul>
        )}
        {isOwner && (
          <form className="flex flex-wrap items-end gap-3" onSubmit={add} noValidate>
            <div className="min-w-56 flex-1 space-y-2">
              <Label htmlFor="member-email">Add a member by email</Label>
              <Input id="member-email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} aria-invalid={!!fieldError(error, "email")} />
            </div>
            <div className="space-y-2">
              <Label htmlFor="member-role">Role</Label>
              <NativeSelect id="member-role" value={role} onChange={(e) => setRole(e.target.value as ProjectRole)}>
                <option>Member</option>
                <option>Owner</option>
              </NativeSelect>
            </div>
            <Button type="submit" disabled={busy || !email}>{busy ? "Adding…" : "Add"}</Button>
          </form>
        )}
        {isOwner && <p className="text-xs text-muted-foreground">Accounts are created by an administrator in Settings. Owners can add and remove members.</p>}
        {error && (
          <Alert variant="destructive" role="alert"><AlertDescription>{fieldError(error, "email") ?? error.message}</AlertDescription></Alert>
        )}
      </CardContent>
    </Card>
  );
}
