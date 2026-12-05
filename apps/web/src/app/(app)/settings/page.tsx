"use client";

import Link from "next/link";
import { Suspense, useState } from "react";
import { Activity, CircleCheck, KeyRound, Settings, UserPlus } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { EmptyPage, ListPagination, SortableHeader } from "@/components/list-controls";
import { Page } from "@/components/page";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ApiError, api, apiPage, fieldError } from "@/lib/api";
import type { AdminUser, AppConfig, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useListParams, type ListParams, type ListParamsConfig } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

function ChangePasswordCard({ user }: { user: User }) {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setDone(false);
    if (next !== confirm) {
      setError(new ApiError(400, "Please correct the highlighted fields.", { confirm: ["The new passwords do not match."] }));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api("/auth/password", { method: "POST", body: JSON.stringify({ currentPassword: current, newPassword: next }) });
      setCurrent(""); setNext(""); setConfirm(""); setDone(true);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change the password."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);

  return (
    <Card>
      <CardHeader><CardTitle>Change password</CardTitle></CardHeader>
      <CardContent className="text-sm">
        {user.origin === "Demo" ? (
          <p className="text-muted-foreground">The demo account signs in without a password and cannot set one.</p>
        ) : (
          <form className="max-w-sm space-y-3" onSubmit={submit} noValidate>
            <div className="space-y-2">
              <Label htmlFor="current">Current password</Label>
              <Input id="current" type="password" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} />
              {field("currentPassword") && <p className="text-destructive">{field("currentPassword")}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="new">New password (at least 12 characters)</Label>
              <Input id="new" type="password" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} />
              {field("newPassword") && <p className="text-destructive">{field("newPassword")}</p>}
            </div>
            <div className="space-y-2">
              <Label htmlFor="confirm-new">Confirm new password</Label>
              <Input id="confirm-new" type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} />
              {field("confirm") && <p className="text-destructive">{field("confirm")}</p>}
            </div>
            {error && Object.keys(error.fieldErrors).length === 0 && (
              <Alert variant="destructive" role="alert"><AlertDescription>{error.message}</AlertDescription></Alert>
            )}
            {done && (
              <p role="status" className="flex items-center gap-1.5">
                <CircleCheck aria-hidden className="size-4 text-success" strokeWidth={1.75} />
                Password changed.
              </p>
            )}
            <Button type="submit" disabled={busy}>
              <KeyRound aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy ? "Saving…" : "Change password"}
            </Button>
          </form>
        )}
      </CardContent>
    </Card>
  );
}

type UserSortKey = "email" | "name" | "role" | "createdAt";

/** Matches the API's allow-list and fallback (`email` ascending). */
const userListConfig: ListParamsConfig<UserSortKey> = {
  sortKeys: ["email", "name", "role", "createdAt"],
  defaultSort: "email",
  defaultDir: { email: "asc", name: "asc", role: "desc", createdAt: "desc" },
  pageSizes: [25, 50, 100],
  defaultPageSize: 25,
};

const createdDate = new Intl.DateTimeFormat(undefined, { year: "numeric", month: "short", day: "numeric" });

/** Built from the URL only. `take` is always sent: without it the API returns every user. */
function usersPath(params: ListParams<UserSortKey>): string {
  const qs = new URLSearchParams();
  if (params.sorted) {
    qs.set("sort", params.sort);
    qs.set("dir", params.dir);
  }
  if (params.skip > 0) qs.set("skip", String(params.skip));
  qs.set("take", String(params.pageSize));
  return `/users?${qs.toString()}`;
}

function UsersTable({ version }: { version: number }) {
  const params = useListParams(userListConfig);
  const { data, error, loading, reload } = useApi<{ total: number; items: AdminUser[] }>(usersPath(params), version, {
    fetcher: (p) => apiPage<AdminUser>(p),
    keepPrevious: true,
  });

  const header = (
    <TableHeader>
      <TableRow>
        <SortableHeader label="Name" sortKey="name" params={params} className="w-full sm:w-auto" />
        <SortableHeader label="Email" sortKey="email" params={params} className="hidden sm:table-cell" />
        <SortableHeader label="Role" sortKey="role" params={params} />
        <TableHead>Origin</TableHead>
        <SortableHeader label="Created" sortKey="createdAt" params={params} align="right" className="hidden sm:table-cell" />
      </TableRow>
    </TableHeader>
  );
  const panel = "overflow-x-auto rounded-md border bg-card";

  if (error) return <ErrorBlock message={error} onRetry={reload} />;
  if (!data) {
    return loading ? (
      <div data-slot="table-panel" className={panel}>
        <Table aria-label="Users">{header}</Table>
        <div className="border-t px-3 py-2">
          <LoadingBlock rows={3} rowClassName="h-9 rounded-sm" />
        </div>
      </div>
    ) : null;
  }
  if (data.total === 0) return <p className="text-muted-foreground">No users yet.</p>;
  if (data.items.length === 0) return <EmptyPage firstPageHref={params.hrefFor({ page: null })} />;

  return (
    <div data-slot="table-panel" className={panel}>
      <Table aria-label="Users">
        {header}
        <TableBody aria-busy={loading || undefined} className={cn("transition-opacity motion-reduce:transition-none", loading && "opacity-60")}>
          {data.items.map((u) => (
            <TableRow key={u.id}>
              <TableCell className="max-w-0 sm:max-w-64">
                <p className="truncate leading-5 font-medium">{u.displayName}</p>
                {/* Below sm the Email column hides, so the email shows as a second line here (the row grows to 40px). */}
                <p className="truncate text-xs leading-4 text-muted-foreground sm:hidden">{u.email}</p>
              </TableCell>
              <TableCell className="hidden max-w-72 truncate text-muted-foreground sm:table-cell">{u.email}</TableCell>
              <TableCell className="whitespace-nowrap">{u.isAdmin ? "Administrator" : "User"}</TableCell>
              <TableCell><OriginBadge origin={u.origin} /></TableCell>
              <TableCell className="hidden text-right text-muted-foreground tabular-nums sm:table-cell">
                <time dateTime={u.createdAt}>{createdDate.format(new Date(u.createdAt))}</time>
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      <ListPagination total={data.total} params={params} itemCount={data.items.length} />
    </div>
  );
}

function UsersCard() {
  // Bumped after a user is created, so the current page reloads.
  const [version, setVersion] = useState(0);
  const [email, setEmail] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [isAdmin, setIsAdmin] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function create(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api("/users", { method: "POST", body: JSON.stringify({ email, displayName, password, isAdmin }) });
      setEmail(""); setDisplayName(""); setPassword(""); setIsAdmin(false);
      setVersion((v) => v + 1);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the user."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);

  return (
    <Card>
      <CardHeader><CardTitle>Users</CardTitle></CardHeader>
      <CardContent className="space-y-4 text-sm">
        <UsersTable version={version} />
        <form className="grid max-w-xl gap-3 sm:grid-cols-2" onSubmit={create} noValidate>
          <div className="space-y-2">
            <Label htmlFor="new-user-name">Name</Label>
            <Input id="new-user-name" value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
            {field("displayName") && <p className="text-destructive">{field("displayName")}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="new-user-email">Email</Label>
            <Input id="new-user-email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} />
            {field("email") && <p className="text-destructive">{field("email")}</p>}
          </div>
          <div className="space-y-2">
            <Label htmlFor="new-user-password">Initial password (at least 12 characters)</Label>
            <Input id="new-user-password" type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} />
            {field("password") && <p className="text-destructive">{field("password")}</p>}
          </div>
          <label className="flex items-center gap-2 self-end pb-2">
            <Checkbox checked={isAdmin} onCheckedChange={(v) => setIsAdmin(v)} />
            Administrator
          </label>
          {error && Object.keys(error.fieldErrors).length === 0 && (
            <Alert variant="destructive" role="alert" className="sm:col-span-2"><AlertDescription>{error.message}</AlertDescription></Alert>
          )}
          <div className="sm:col-span-2">
            <Button type="submit" disabled={busy}>
              <UserPlus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              {busy ? "Creating…" : "Create user"}
            </Button>
          </div>
        </form>
        <p className="text-xs text-muted-foreground">Share the initial password privately. The user can change it in Settings.</p>
      </CardContent>
    </Card>
  );
}

export default function SettingsPage() {
  const me = useApi<User>("/auth/me");
  const config = useApi<AppConfig>("/config");

  return (
    <Page crumbs={[{ label: "Settings", icon: Settings }]} width="default">
    <div className="space-y-6">

      <Card>
        <CardHeader><CardTitle>Account</CardTitle></CardHeader>
        <CardContent className="space-y-1 text-sm">
          {me.loading && <LoadingBlock rows={1} />}
          {me.error && <ErrorBlock message={me.error} onRetry={me.reload} />}
          {me.data && (
            <>
              <p className="flex items-center gap-2">
                {me.data.displayName} <OriginBadge origin={me.data.origin} />
                {me.data.isAdmin && <Badge variant="outline">Administrator</Badge>}
              </p>
              <p className="text-muted-foreground">{me.data.email}</p>
            </>
          )}
        </CardContent>
      </Card>

      {me.data && <ChangePasswordCard user={me.data} />}
      {/* The users table keeps its sort and page in the URL (useSearchParams), so it renders inside Suspense. */}
      {me.data?.isAdmin && (
        <Suspense fallback={<LoadingBlock rows={3} />}>
          <UsersCard />
        </Suspense>
      )}
      {me.data?.isAdmin && (
        <Card>
          <CardHeader><CardTitle>Operations</CardTitle></CardHeader>
          <CardContent className="space-y-2 text-sm">
            <p className="text-muted-foreground">Inspect investigation jobs that failed or used all their attempts, and retry them.</p>
            <Link href="/settings/operations" data-slot="button" className={buttonVariants({ variant: "outline" })}>
              <Activity aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              Open operations
            </Link>
          </CardContent>
        </Card>
      )}

      <Card>
        <CardHeader><CardTitle>Deployment</CardTitle></CardHeader>
        <CardContent className="space-y-1 text-sm">
          {config.loading && <LoadingBlock rows={1} />}
          {config.error && <ErrorBlock message={config.error} onRetry={config.reload} />}
          {config.data && (
            <>
              <p>Profile: <strong>{config.data.profile}</strong></p>
              {config.data.demoMode && (
                <p className="text-muted-foreground">The demo profile seeds sample data labelled DEMO DATA. Use the standard profile for real projects.</p>
              )}
            </>
          )}
        </CardContent>
      </Card>
    </div>
    </Page>
  );
}
