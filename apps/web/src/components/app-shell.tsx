"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState, useSyncExternalStore } from "react";
import {
  Blocks,
  ChevronDown,
  FolderKanban,
  House,
  LogOut,
  Search,
  Settings,
  ShieldCheck,
  Siren,
  SquarePen,
  TextSearch,
} from "lucide-react";
import { BrandMark, BrandName } from "@/components/brand";
import { NotificationBell } from "@/components/notification-bell";
import { buttonVariants } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { api, apiPage, markSigningOut } from "@/lib/api";
import { readTheme, subscribeTheme, writeTheme, type Theme } from "@/lib/theme";
import { cn } from "@/lib/utils";
import type { AppConfig, Project, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

type Item = { href: string; label: string; icon: typeof House };

const primary: Item[] = [
  { href: "/", label: "Overview", icon: House },
  { href: "/incidents", label: "Incidents", icon: Siren },
  { href: "/search", label: "Search", icon: TextSearch },
  { href: "/approvals", label: "Approvals", icon: ShieldCheck },
];

const workspace: Item[] = [
  { href: "/projects", label: "Projects", icon: FolderKanban },
  { href: "/integrations", label: "Integrations", icon: Blocks },
  { href: "/settings", label: "Settings", icon: Settings },
];

/** Fired after the signed-in user's own record changed (for example a new password), so every view reloads it. */
export const ME_CHANGED = "hauntops:me-changed";

/**
 * Approvals waiting for a decision, for the badge in the navigation. Refreshed when the page changes and every minute;
 * a failed request just hides the badge.
 */
function usePendingApprovals(pathname: string): number {
  const [count, setCount] = useState(0);
  useEffect(() => {
    let cancelled = false;
    const load = () => apiPage<unknown>("/approvals?status=Pending&take=1", { background: true })
      .then((r) => { if (!cancelled) setCount(r.total); })
      .catch(() => { if (!cancelled) setCount(0); });
    void load();
    const timer = setInterval(() => void load(), 60_000);
    return () => { cancelled = true; clearInterval(timer); };
  }, [pathname]);
  return count;
}

const isActive = (pathname: string, href: string) => (href === "/" ? pathname === "/" : pathname === href || pathname.startsWith(`${href}/`));

function NavLink({ item, pathname, count }: { item: Item; pathname: string; count?: number }) {
  const active = isActive(pathname, item.href);
  const Icon = item.icon;
  // The count is the link's description, not part of its name, so "Approvals" stays "Approvals" for screen readers.
  const descriptionId = count ? `nav-count-${item.href.slice(1) || "home"}` : undefined;
  return (
    <>
      <Link
        href={item.href}
        aria-current={active ? "page" : undefined}
        aria-describedby={descriptionId}
        className={cn(
          "flex h-8 items-center gap-2 rounded-lg px-2 text-sm font-medium whitespace-nowrap transition-colors outline-none focus-visible:ring-2 focus-visible:ring-ring/60",
          active ? "bg-sidebar-accent text-sidebar-accent-foreground" : "text-sidebar-foreground hover:bg-sidebar-accent/70",
        )}
      >
        <Icon aria-hidden className="size-4 shrink-0" strokeWidth={1.75} />
        {item.label}
        {!!count && (
          <span aria-hidden className="ml-auto rounded-full bg-primary px-1.5 text-[11px] leading-4 font-semibold text-primary-foreground tabular-nums">
            {count > 99 ? "99+" : count}
          </span>
        )}
      </Link>
      {descriptionId && <span id={descriptionId} className="sr-only">{count} waiting</span>}
    </>
  );
}

function Group({ label, children }: { label: string; children: React.ReactNode }) {
  const [open, setOpen] = useState(true);
  return (
    <div className="space-y-0.5">
      <button
        type="button"
        aria-expanded={open}
        onClick={() => setOpen((v) => !v)}
        className="flex h-7 w-full items-center justify-between rounded-md px-2 text-xs font-medium text-muted-foreground outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring/60"
      >
        {label}
        <ChevronDown aria-hidden className={cn("size-3.5 transition-transform", !open && "-rotate-90")} />
      </button>
      {open && children}
    </div>
  );
}

function initials(name: string) {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("") || "?";
}

export function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const router = useRouter();
  const me = useApi<User>("/auth/me");
  const config = useApi<AppConfig>("/config");
  const projects = useApi<Project[]>("/projects");

  async function signOut() {
    markSigningOut();
    await api("/auth/logout", { method: "POST" });
    router.push("/login");
  }

  function search(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const q = new FormData(e.currentTarget).get("q")?.toString().trim() ?? "";
    router.push(q ? `/search?q=${encodeURIComponent(q)}` : "/search");
  }

  // A password chosen by an administrator is replaced before anything else: every page leads to Settings until then.
  const mustChange = me.data?.mustChangePassword === true;
  // Settings announces a password change, so the frame stops sending the user back there.
  // The project list is refetched too: it was refused while the password still had to change.
  const reloadMe = me.reload;
  const reloadProjects = projects.reload;
  useEffect(() => {
    const onChanged = () => {
      reloadMe();
      reloadProjects();
    };
    window.addEventListener(ME_CHANGED, onChanged);
    return () => window.removeEventListener(ME_CHANGED, onChanged);
  }, [reloadMe, reloadProjects]);
  // Only current data redirects: during a reload the previous answer is still shown, and right after a password
  // change it would send the user back to Settings.
  const meLoading = me.loading;
  useEffect(() => {
    if (mustChange && !meLoading && pathname !== "/settings") router.replace("/settings");
  }, [mustChange, meLoading, pathname, router]);
  const theme = useSyncExternalStore(subscribeTheme, readTheme, () => "system" as Theme);
  const pending = usePendingApprovals(pathname);

  const name = me.data?.displayName ?? "";

  return (
    <div className="flex min-h-dvh flex-col bg-frame md:h-dvh md:overflow-hidden">
      {/* Top bar on the frame: product, search, account. */}
      <div className="grid h-11 shrink-0 grid-cols-[1fr_auto] items-center gap-3 px-3 md:grid-cols-[1fr_minmax(0,360px)_1fr]">
        <Link href="/" className="flex w-fit items-center gap-2 rounded-md pr-1 outline-none focus-visible:ring-2 focus-visible:ring-ring/60">
          <BrandMark className="size-6" />
          <BrandName className="text-sm" />
        </Link>

        <form role="search" onSubmit={search} className="hidden md:block">
          <label className="relative block">
            <span className="sr-only">Quick search</span>
            <Search aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
            <input
              name="q"
              type="search"
              placeholder="Search"
              className="h-7 w-full appearance-none rounded-lg border border-border bg-background pr-2 pl-8 text-[13px] outline-none placeholder:text-muted-foreground focus-visible:border-ring focus-visible:ring-2 focus-visible:ring-ring/30 [&::-webkit-search-cancel-button]:appearance-none [&::-webkit-search-decoration]:appearance-none"
            />
          </label>
        </form>

        <div className="flex items-center justify-end gap-2">
          <NotificationBell />
          <DropdownMenu>
            <DropdownMenuTrigger
              aria-label="Account menu"
              className="grid size-6 place-items-center rounded-full bg-primary text-[11px] font-semibold text-primary-foreground outline-none focus-visible:ring-2 focus-visible:ring-ring/60 focus-visible:ring-offset-2"
            >
              {name ? initials(name) : ""}
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-56">
              <DropdownMenuGroup>
                <DropdownMenuLabel className="truncate">{name || "Signed in"}</DropdownMenuLabel>
                {me.data?.email && <DropdownMenuLabel className="-mt-1 truncate font-normal">{me.data.email}</DropdownMenuLabel>}
              </DropdownMenuGroup>
              <DropdownMenuSeparator />
              <DropdownMenuItem onClick={() => router.push("/settings")}>
                <Settings aria-hidden strokeWidth={1.75} />
                Settings
              </DropdownMenuItem>
              <DropdownMenuSeparator />
              <DropdownMenuGroup>
                <DropdownMenuLabel>Theme</DropdownMenuLabel>
                <DropdownMenuRadioGroup value={theme} onValueChange={(v) => writeTheme(v as Theme)}>
                  <DropdownMenuRadioItem value="system">System</DropdownMenuRadioItem>
                  <DropdownMenuRadioItem value="light">Light</DropdownMenuRadioItem>
                  <DropdownMenuRadioItem value="dark">Dark</DropdownMenuRadioItem>
                </DropdownMenuRadioGroup>
              </DropdownMenuGroup>
              <DropdownMenuSeparator />
              <DropdownMenuItem onClick={() => void signOut()}>
                <LogOut aria-hidden strokeWidth={1.75} />
                Sign out
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
      </div>

      {/* One white panel inset on the frame: sidebar and content, split by a hairline. */}
      <div className="mx-2 mb-2 flex min-h-0 flex-1 flex-col overflow-hidden rounded-lg border bg-background md:flex-row">
        <aside className="flex shrink-0 flex-col border-b bg-sidebar md:w-62 md:border-r md:border-b-0">
          <div className="hidden px-3 pt-3 md:block">
            <Link href="/incidents/new" data-slot="button" className={buttonVariants({ variant: "outline", className: "w-full justify-start font-medium" })}>
              <SquarePen aria-hidden data-icon="inline-start" strokeWidth={1.75} />
              New incident
            </Link>
          </div>

          <nav aria-label="Primary" className="flex gap-1 overflow-x-auto p-2 md:flex-1 md:flex-col md:gap-4 md:overflow-y-auto md:p-3">
            <div className="flex gap-0.5 md:flex-col">
              {primary.map((i) => <NavLink key={i.href} item={i} pathname={pathname} count={i.href === "/approvals" ? pending : undefined} />)}
            </div>
            <div className="flex gap-0.5 md:hidden">
              {workspace.map((i) => <NavLink key={i.href} item={i} pathname={pathname} />)}
            </div>
            <div className="hidden md:block">
              <Group label="Workspace">
                {workspace.map((i) => <NavLink key={i.href} item={i} pathname={pathname} />)}
              </Group>
            </div>
            {projects.data && projects.data.length > 0 && (
              <div className="hidden md:block">
                <Group label="Projects">
                  <ul>
                    {projects.data.slice(0, 6).map((p) => {
                      const href = `/projects/${p.id}`;
                      const active = pathname === href;
                      return (
                        <li key={p.id}>
                          <Link
                            href={href}
                            aria-current={active ? "page" : undefined}
                            className={cn(
                              "flex h-8 items-center gap-2 rounded-lg px-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/60",
                              active ? "bg-sidebar-accent text-sidebar-accent-foreground" : "text-sidebar-foreground hover:bg-sidebar-accent/70",
                            )}
                          >
                            <span aria-hidden className="grid size-5 shrink-0 place-items-center rounded bg-secondary text-[10px] font-semibold">
                              {initials(p.name)}
                            </span>
                            <span className="truncate">{p.name}</span>
                          </Link>
                        </li>
                      );
                    })}
                  </ul>
                </Group>
              </div>
            )}
          </nav>

          {config.data?.demoMode && (
            <div className="border-t p-2 md:p-3">
              <div role="note" className="rounded-md border border-warning/50 bg-warning/15 px-2.5 py-2 text-xs leading-4 text-foreground">
                <strong className="font-semibold">Demo profile.</strong> Sample projects, incidents and investigation output are{" "}
                <strong className="font-semibold">DEMO DATA</strong> or <strong className="font-semibold">recorded runs</strong>, not live evidence.
              </div>
            </div>
          )}
        </aside>

        {/* Each page renders its own header (breadcrumb and actions) and body through <Page>. */}
        <main className="flex min-h-0 min-w-0 flex-1 flex-col overflow-y-auto bg-frame">{children}</main>
      </div>
    </div>
  );
}
