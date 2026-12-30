"use client";

import { avatarTone, initials } from "@/lib/initials";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import {
  Blocks,
  ChevronDown,
  FolderKanban,
  House,
  LogOut,
  Plus,
  Search,
  Settings,
  ShieldCheck,
  Siren,
  TextSearch,
} from "lucide-react";
import { BrandMark, BrandName, GitHubMark } from "@/components/brand";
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
import { EXTERNAL_LINK, REPOSITORY_URL } from "@/lib/links";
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

/** A 32px sidebar row: grey pill for the current page, a lighter fill on hover. */
const rowClass = (active: boolean) =>
  cn(
    "flex h-8 items-center gap-2.5 rounded-md px-2 text-sm font-medium whitespace-nowrap transition-colors outline-none focus-visible:ring-2 focus-visible:ring-ring/60 motion-reduce:transition-none",
    active ? "bg-sidebar-accent text-sidebar-accent-foreground" : "text-sidebar-foreground hover:bg-sidebar-accent/60",
  );

function NavLink({ item, pathname, count }: { item: Item; pathname: string; count?: number }) {
  const active = isActive(pathname, item.href);
  const Icon = item.icon;
  // The count is the link's description, not part of its name, so "Approvals" stays "Approvals" for screen readers.
  const descriptionId = count ? `nav-count-${item.href.slice(1) || "home"}` : undefined;
  return (
    <>
      <Link href={item.href} aria-current={active ? "page" : undefined} aria-describedby={descriptionId} className={rowClass(active)}>
        <Icon aria-hidden className="size-[18px] shrink-0" strokeWidth={1.6} />
        {item.label}
        {!!count && (
          <span aria-hidden className="ml-auto rounded-full bg-primary px-1.5 text-[11px] leading-[18px] font-semibold text-primary-foreground tabular-nums">
            {count > 99 ? "99+" : count}
          </span>
        )}
      </Link>
      {descriptionId && <span id={descriptionId} className="sr-only">{count} waiting</span>}
    </>
  );
}

/** A group with a small uppercase label, like a pinned list. Optional collapse; the Workspace links always stay. */
function Group({ label, collapsible = true, children }: { label: string; collapsible?: boolean; children: React.ReactNode }) {
  const [open, setOpen] = useState(true);
  const labelClass = "flex h-7 w-full items-center gap-1 rounded-md px-1 text-[11px] font-semibold tracking-[0.08em] text-muted-foreground uppercase";
  return (
    <div className="space-y-0.5">
      {collapsible ? (
        <button
          type="button"
          aria-expanded={open}
          onClick={() => setOpen((v) => !v)}
          className={cn(labelClass, "outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring/60")}
        >
          <ChevronDown aria-hidden className={cn("size-3.5 transition-transform motion-reduce:transition-none", !open && "-rotate-90")} />
          {label}
        </button>
      ) : (
        <p className={cn(labelClass, "pl-2")}>{label}</p>
      )}
      {(open || !collapsible) && children}
    </div>
  );
}


/** The sidebar's search row: an input that looks like a nav row, with the Ctrl K shortcut that focuses it from anywhere. */
function SidebarSearch() {
  const router = useRouter();
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // Only while the box is shown (from md): below it the browser keeps its own shortcut.
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k" && input.current?.checkVisibility()) {
        e.preventDefault();
        input.current.focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  function search(e: React.FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const q = new FormData(e.currentTarget).get("q")?.toString().trim() ?? "";
    router.push(q ? `/search?q=${encodeURIComponent(q)}` : "/search");
    input.current?.blur();
  }
  return (
    <form role="search" aria-label="Site search" onSubmit={search}>
      <label className="group relative flex h-8 items-center rounded-md transition-colors focus-within:bg-background focus-within:ring-2 focus-within:ring-ring/40 hover:bg-sidebar-accent/60 motion-reduce:transition-none">
        <span className="sr-only">Quick search</span>
        <Search aria-hidden className="pointer-events-none absolute left-2 size-[18px] text-sidebar-foreground" strokeWidth={1.6} />
        <input
          ref={input}
          name="q"
          type="search"
          placeholder="Quick search"
          className="h-full w-full appearance-none bg-transparent pr-14 pl-[2.125rem] text-sm font-medium text-foreground outline-none placeholder:text-sidebar-foreground [&::-webkit-search-cancel-button]:appearance-none"
        />
        <kbd aria-hidden className="pointer-events-none absolute right-2 text-xs font-normal text-muted-foreground group-focus-within:hidden">Ctrl K</kbd>
      </label>
    </form>
  );
}

function AccountMenu({ me, onSignOut }: { me: User | null; onSignOut: () => void }) {
  const router = useRouter();
  const theme = useSyncExternalStore(subscribeTheme, readTheme, () => "system" as Theme);
  const name = me?.displayName ?? "";
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        aria-label="Account menu"
        className={cn("grid size-7 place-items-center rounded-full text-[11px] font-semibold outline-none focus-visible:ring-2 focus-visible:ring-ring/60 focus-visible:ring-offset-2", name ? avatarTone(me?.id ?? name) : "bg-muted")}
      >
        {name ? initials(name) : ""}
      </DropdownMenuTrigger>
      <DropdownMenuContent side="top" align="start" className="w-56">
        <DropdownMenuGroup>
          <DropdownMenuLabel className="truncate">{name || "Signed in"}</DropdownMenuLabel>
          {me?.email && <DropdownMenuLabel className="-mt-1 truncate font-normal">{me.email}</DropdownMenuLabel>}
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuItem onClick={() => router.push("/settings")}>
          <Settings aria-hidden strokeWidth={1.75} />
          Settings
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuGroup>
          <DropdownMenuLabel>Appearance</DropdownMenuLabel>
          <DropdownMenuRadioGroup value={theme} onValueChange={(v) => writeTheme(v as Theme)}>
            <DropdownMenuRadioItem value="system">System</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="light">Light</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="dark">Dark</DropdownMenuRadioItem>
          </DropdownMenuRadioGroup>
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuItem onClick={onSignOut}>
          <LogOut aria-hidden strokeWidth={1.75} />
          Sign out
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

function ProjectLinks({ projects, pathname }: { projects: Project[]; pathname: string }) {
  return (
    <ul className="space-y-0.5">
      {projects.slice(0, 6).map((p) => {
        const href = `/projects/${p.id}`;
        const active = pathname === href;
        return (
          <li key={p.id}>
            <Link href={href} aria-current={active ? "page" : undefined} className={cn(rowClass(active), "font-normal")}>
              <span aria-hidden className={cn("grid size-[18px] shrink-0 place-items-center rounded-[5px] text-[9px] font-bold", avatarTone(p.id))}>
                {initials(p.name)}
              </span>
              <span className="truncate">{p.name}</span>
              {p.openIncidents > 0 && <span className="ml-auto text-xs text-muted-foreground tabular-nums">{p.openIncidents}</span>}
            </Link>
          </li>
        );
      })}
    </ul>
  );
}

/** The demo notice as a small card at the foot of the sidebar, where the reference keeps its setup card. */
function DemoCard() {
  return (
    <div role="note" className="rounded-card border bg-background px-3 py-2 text-xs md:p-3 leading-[1.45] shadow-[0_1px_2px_rgb(0_0_0/0.04)]">
      <p className="flex items-center justify-between gap-2">
        <strong className="text-[13px] font-bold">Demo profile</strong>
        <span className="rounded-sm bg-warning/15 px-1.5 py-px text-[10px] font-semibold tracking-wide text-foreground">DEMO DATA</span>
      </p>
      <p className="mt-0.5 text-muted-foreground md:hidden">Sample data and recorded runs, not live evidence.</p>
      <p className="mt-1 hidden text-muted-foreground md:block">
        Sample projects, incidents and investigation output are <strong className="font-semibold text-foreground">DEMO DATA</strong> or{" "}
        <strong className="font-semibold text-foreground">recorded runs</strong>, not live evidence.
      </p>
    </div>
  );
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
  const pending = usePendingApprovals(pathname);
  const account = <AccountMenu me={me.data ?? null} onSignOut={() => void signOut()} />;

  return (
    <div className="relative flex min-h-dvh flex-col bg-background md:h-dvh md:flex-row md:overflow-hidden">
      {/*
        One sidebar for every width. Below md it wraps into a top bar (brand and account on one line, navigation and the
        demo note below); from md it is a column with the account row at its foot. Order classes move the account row,
        so the account menu and the notification bell exist once and poll once.
      */}
      <aside aria-label="Sidebar" className="flex shrink-0 flex-wrap border-b bg-sidebar md:w-[248px] md:flex-col md:flex-nowrap md:border-r md:border-b-0">
        {/* Workspace header: the product and what the sidebar is scoped to. */}
        <div className="order-1 flex h-14 min-w-0 flex-1 items-center px-3 md:h-auto md:flex-none md:pt-3 md:pb-2">
          <Link href="/" className="flex min-w-0 flex-1 items-center gap-2.5 rounded-md p-1 outline-none hover:bg-sidebar-accent/60 focus-visible:ring-2 focus-visible:ring-ring/60">
            <BrandMark className="size-7" />
            <span className="min-w-0 leading-tight">
              <BrandName className="block text-[15px]" />
              <span className="block truncate text-xs text-muted-foreground">{config.data?.demoMode ? "Demo workspace" : "All projects"}</span>
            </span>
          </Link>
        </div>

        <div className="order-3 hidden w-full space-y-1 px-3 md:order-2 md:block">
          <Link href="/incidents/new" data-slot="button" className={buttonVariants({ className: "mb-2 h-8 w-full justify-start gap-2 px-2.5 font-semibold" })}>
            <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            New incident
          </Link>
          <SidebarSearch />
        </div>

        <nav aria-label="Primary" className="order-3 flex w-full gap-1 overflow-x-auto px-3 pb-2 [scrollbar-width:none] [&::-webkit-scrollbar]:hidden md:mt-0.5 md:min-h-0 md:flex-1 md:flex-col md:gap-5 md:overflow-y-auto md:pt-0 md:pb-3">
          <div className="flex gap-0.5 md:flex-col">
            {primary.map((i) => <NavLink key={i.href} item={i} pathname={pathname} count={i.href === "/approvals" ? pending : undefined} />)}
            <div className="flex gap-0.5 md:hidden">
              {workspace.map((i) => <NavLink key={i.href} item={i} pathname={pathname} />)}
            </div>
          </div>
          <div className="hidden md:block">
            <Group label="Workspace" collapsible={false}>
              {workspace.map((i) => <NavLink key={i.href} item={i} pathname={pathname} />)}
            </Group>
          </div>
          {projects.data && projects.data.length > 0 && (
            <div className="hidden md:block">
              <Group label="Projects">
                <ProjectLinks projects={projects.data} pathname={pathname} />
              </Group>
            </div>
          )}
        </nav>

        {config.data?.demoMode && (
          <div className="order-4 w-full px-3 pb-2 md:px-2.5">
            <DemoCard />
          </div>
        )}
        {/* The account row: at the foot from md, as in the reference; beside the brand below md. */}
        <div className="order-2 flex h-14 items-center gap-1 pr-3 md:order-5 md:h-12 md:border-t md:px-3">
          {account}
          <span className="hidden min-w-0 flex-1 truncate pl-1.5 text-[13px] font-medium md:block">{me.data?.displayName}</span>
          <NotificationBell side="top" align="start" />
          <a
            href={REPOSITORY_URL}
            {...EXTERNAL_LINK}
            aria-label="HauntOps on GitHub"
            className={buttonVariants({ variant: "ghost", size: "icon-sm", className: "text-sidebar-foreground" })}
          >
            <GitHubMark />
          </a>
          {/* Below md, Settings is in the navigation row. */}
          <span className="hidden md:contents">
            <Link
              href="/settings"
              aria-label="Settings"
              className={buttonVariants({ variant: "ghost", size: "icon-sm", className: "text-sidebar-foreground" })}
            >
              <Settings aria-hidden strokeWidth={1.6} />
            </Link>
          </span>
        </div>
      </aside>

      {/* Each page renders its own top bar (breadcrumb and actions) and body through <Page>. */}
      {/* relative: absolutely positioned descendants (sr-only labels, hidden form inputs) must scroll and clip with the
          content. Without it they are placed against the page, which then grows a second scrollbar of empty space. */}
      <main className="relative flex min-h-0 min-w-0 flex-1 flex-col overflow-y-auto">{children}</main>
    </div>
  );
}
