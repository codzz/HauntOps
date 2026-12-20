"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { Suspense, useEffect, useState } from "react";
import { Activity, CircleCheck, KeyRound, LogOut, UserPlus } from "lucide-react";
import { ConfirmButton } from "@/components/confirm-button";
import { OriginBadge } from "@/components/badges";
import { EmptyPage, ListPagination, SortableHeader } from "@/components/list-controls";
import { ApiKeysCard } from "@/components/api-keys-card";
import { ModelProfilesCard } from "@/components/model-profiles-card";
import { AccountNotificationsCard } from "@/components/notification-settings";
import { ModelProviderCard } from "@/components/model-provider-card";
import { ModelUsageCard } from "@/components/model-usage-card";
import { AuditCard } from "@/components/audit-card";
import { ME_CHANGED } from "@/components/app-shell";
import { UserActions } from "@/components/user-actions";
import { AdminProjectsCard } from "@/components/admin-projects-card";
import { EmailCard } from "@/components/email-card";
import { InvitationsCard } from "@/components/invitations-card";
import { SecurityCard } from "@/components/security-card";
import { SystemStatusCard } from "@/components/system-status-card";
import { Page, SectionBar } from "@/components/page";
import { Anchor, SectionNav, type NavGroup } from "@/components/section-nav";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ApiError, api, apiPage, fieldError, markSigningOut } from "@/lib/api";
import type { AdminUser, AppConfig, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useListParams, type ListParams, type ListParamsConfig } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

/** The signed-in user's display name, shown to project members and in the audit trail. */
function DisplayNameForm({ user, onChanged }: { user: User; onChanged: () => void }) {
  const [name, setName] = useState(user.displayName);
  const [error, setError] = useState<ApiError | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  if (user.origin === "Demo") return null;

  async function save(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      await api("/auth/me", { method: "PATCH", body: JSON.stringify({ displayName: name }) });
      setSaved(true);
      onChanged();
      window.dispatchEvent(new Event(ME_CHANGED));
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not change the name."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="flex max-w-md flex-wrap items-end gap-2 pt-3" onSubmit={save} noValidate>
      <div className="min-w-48 flex-1 space-y-2">
        <Label htmlFor="display-name">Display name</Label>
        <Input id="display-name" value={name} onChange={(e) => setName(e.target.value)} aria-invalid={!!fieldError(error, "displayName")} />
      </div>
      <Button type="submit" variant="outline" disabled={busy || name.trim() === user.displayName}>{busy ? "Saving…" : "Save name"}</Button>
      <p role="status" aria-live="polite" className="w-full text-sm">
        {fieldError(error, "displayName") ?? (error ? error.message : saved ? "Name saved." : "")}
      </p>
    </form>
  );
}

function ChangePasswordCard({ user, onChanged }: { user: User; onChanged: () => void }) {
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
      onChanged();
      window.dispatchEvent(new Event(ME_CHANGED));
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

function UsersTable({ version, meId }: { version: number; meId: string | null }) {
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
        <TableHead><span className="sr-only">Actions</span></TableHead>
      </TableRow>
    </TableHeader>
  );
  const panel = "overflow-x-auto";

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
              <TableCell className="whitespace-nowrap">
                {u.isAdmin ? "Administrator" : "User"}
                {u.isDisabled && <Badge variant="outline" className="ml-2">Disabled</Badge>}
                {!u.isDisabled && u.mustChangePassword && <Badge variant="outline" className="ml-2 text-muted-foreground">Password to change</Badge>}
              </TableCell>
              <TableCell><OriginBadge origin={u.origin} /></TableCell>
              <TableCell className="hidden text-right text-muted-foreground tabular-nums sm:table-cell">
                <time dateTime={u.createdAt}>{createdDate.format(new Date(u.createdAt))}</time>
              </TableCell>
              <TableCell className="w-10 text-right">
                {u.id !== meId && <UserActions user={u} onChanged={reload} />}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      <ListPagination total={data.total} params={params} itemCount={data.items.length} />
    </div>
  );
}

function UsersCard({ meId }: { meId: string | null }) {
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
        <UsersTable version={version} meId={meId} />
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
        <p className="text-xs text-muted-foreground">Share the initial password privately. The user must choose their own at the first sign-in.</p>
      </CardContent>
    </Card>
  );
}

/**
 * Links such as /settings#model point at cards that render only after the signed-in user has loaded, too late for the
 * browser's own jump. Once they render, the target is scrolled into view and kept there while the cards above it load
 * and grow, until the layout settles (3 s) or the user scrolls.
 */
function useScrollToHash(ready: boolean) {
  useEffect(() => {
    const id = ready ? decodeURIComponent(window.location.hash.slice(1)) : "";
    const target = id ? document.getElementById(id) : null;
    if (!target) return;
    const keep = () => target.scrollIntoView({ block: "start" });
    keep();
    const observer = new ResizeObserver(keep);
    if (target.parentElement) observer.observe(target.parentElement);
    const stop = () => observer.disconnect();
    const timer = window.setTimeout(stop, 3000);
    const events = ["wheel", "touchstart", "keydown"] as const;
    events.forEach((e) => window.addEventListener(e, stop, { once: true, passive: true }));
    return () => {
      stop();
      window.clearTimeout(timer);
      events.forEach((e) => window.removeEventListener(e, stop));
    };
  }, [ready]);
}

/** The settings column: account sections for everyone, administration for administrators. */
function navGroups(ready: boolean, me: User | null): NavGroup[] {
  const account = [
    { id: "account", label: "Profile" },
    ...(me && (me.hasPassword || me.origin === "Demo") ? [{ id: "password", label: "Password" }] : []),
    ...(ready ? [
      { id: "security", label: "Two-step sign-in" },
      { id: "email", label: "Email" },
      { id: "notifications", label: "Notifications" },
      { id: "api-keys", label: "API keys" },
    ] : []),
  ];
  const admin = ready && me?.isAdmin ? [
    { id: "users", label: "Users" },
    { id: "invitations", label: "Invitations" },
    { id: "projects", label: "Projects" },
    { id: "status", label: "System status" },
    { id: "model", label: "AI model" },
    { id: "model-profiles", label: "Model profiles" },
    { id: "usage", label: "Model usage" },
    { id: "operations", label: "Operations" },
    { id: "audit", label: "Audit log" },
  ] : [];
  return [
    { label: "Your account", sections: account },
    { label: "Administration", sections: admin },
    { label: "Installation", sections: [{ id: "deployment", label: "Deployment" }] },
  ];
}

export default function SettingsPage() {
  const router = useRouter();
  const me = useApi<User>("/auth/me");
  const config = useApi<AppConfig>("/config");
  const [profilesVersion, setProfilesVersion] = useState(0);
  const [modelVersion, setModelVersion] = useState(0);
  // Until a password an administrator chose is replaced, the API answers 403 to everything else, so only the account
  // and password cards are shown.
  const ready = me.data !== null && !me.data.mustChangePassword;
  useScrollToHash(ready);

  return (
    <Page crumbs={[{ label: "Settings" }]} description="Your account, and for administrators the people, projects, AI model and health of this installation.">
    <div className="grid gap-8 lg:grid-cols-[13.5rem_minmax(0,1fr)]">
      <aside className="hidden lg:block">
        <div className="sticky top-20">
          <SectionNav label="Settings sections" groups={navGroups(ready, me.data)} />
        </div>
      </aside>
    <div className="min-w-0 max-w-4xl space-y-6">
      {/* Below lg the column is hidden; the same sections as a row of jump links. */}
      <div className="lg:hidden">
        <SectionBar sections={navGroups(ready, me.data).flatMap((g) => g.sections)} />
      </div>

      <Anchor id="account">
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
              <DisplayNameForm user={me.data} onChanged={me.reload} />
              <div className="pt-2">
                <ConfirmButton size="default" confirmVariant="default"
                               title="Sign out everywhere?"
                               description="Every session of this account ends, on every device and browser, including this one. Sign in again afterwards."
                               confirmLabel="Sign out everywhere"
                               confirmIcon={<LogOut aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                               onConfirm={() => { markSigningOut(); void api("/auth/logout-everywhere", { method: "POST" }).then(() => router.push("/login")); }}>
                  <LogOut aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                  Sign out everywhere
                </ConfirmButton>
              </div>
            </>
          )}
        </CardContent>
      </Card>
      </Anchor>

      {me.data?.mustChangePassword && (
        <Alert role="alert">
          <AlertDescription>
            An administrator chose your current password. Choose your own below before you continue; the rest of HauntOps opens once it is changed.
          </AlertDescription>
        </Alert>
      )}
      {me.data && (me.data.hasPassword || me.data.origin === "Demo") && <Anchor id="password"><ChangePasswordCard user={me.data} onChanged={me.reload} /></Anchor>}
      {me.data && !me.data.hasPassword && me.data.origin !== "Demo" && (
        <Card>
          <CardHeader><CardTitle>Sign-in</CardTitle></CardHeader>
          <CardContent className="text-sm text-muted-foreground">
            You sign in with {config.data?.oidc?.displayName ?? "single sign-on"}. Your password, two-step sign-in and email are managed there.
          </CardContent>
        </Card>
      )}
      {ready && me.data && <Anchor id="security"><SecurityCard user={me.data} onChanged={me.reload} /></Anchor>}
      {ready && me.data && <Anchor id="email"><EmailCard user={me.data} onChanged={me.reload} /></Anchor>}
      {ready && me.data && <Anchor id="notifications"><AccountNotificationsCard /></Anchor>}
      {ready && me.data && <Anchor id="api-keys"><ApiKeysCard /></Anchor>}
      {/* The users table keeps its sort and page in the URL (useSearchParams), so it renders inside Suspense. */}
      {ready && me.data?.isAdmin && (
        <Anchor id="users">
          <Suspense fallback={<LoadingBlock rows={3} />}>
            <UsersCard meId={me.data?.id ?? null} />
          </Suspense>
        </Anchor>
      )}
      {ready && me.data?.isAdmin && <Anchor id="invitations"><InvitationsCard emailEnabled={config.data?.emailEnabled ?? false} /></Anchor>}
      {ready && me.data?.isAdmin && <Anchor id="projects"><AdminProjectsCard meId={me.data.id} /></Anchor>}
      {ready && me.data?.isAdmin && <Anchor id="status"><SystemStatusCard /></Anchor>}
      {ready && me.data?.isAdmin && <Anchor id="model"><ModelProviderCard refreshKey={profilesVersion} onSaved={() => setModelVersion((v) => v + 1)} /></Anchor>}
      {ready && me.data?.isAdmin && <Anchor id="model-profiles"><ModelProfilesCard refreshKey={modelVersion} onChanged={() => setProfilesVersion((v) => v + 1)} /></Anchor>}
      {ready && me.data?.isAdmin && <Anchor id="usage"><ModelUsageCard projectId={null} /></Anchor>}
      {ready && me.data?.isAdmin && (
        <Anchor id="operations">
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
        </Anchor>
      )}

      {ready && me.data?.isAdmin && <Anchor id="audit"><AuditCard installation /></Anchor>}

      <Anchor id="deployment">
      <Card>
        <CardHeader><CardTitle>Deployment</CardTitle></CardHeader>
        <CardContent className="space-y-1 text-sm">
          {config.loading && <LoadingBlock rows={1} />}
          {config.error && <ErrorBlock message={config.error} onRetry={config.reload} />}
          {config.data && (
            <>
              <p>Profile: <strong>{config.data.profile}</strong> · version <strong>{config.data.version}</strong></p>
              {config.data.demoMode && (
                <p className="text-muted-foreground">The demo profile seeds sample data labelled DEMO DATA. Use the standard profile for real projects.</p>
              )}
            </>
          )}
        </CardContent>
      </Card>
      </Anchor>
    </div>
    </div>
    </Page>
  );
}
