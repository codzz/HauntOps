"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { Button } from "@/components/ui/button";
import { api } from "@/lib/api";
import { cn } from "@/lib/utils";
import type { AppConfig, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const nav = [
  { href: "/", label: "Overview" },
  { href: "/projects", label: "Projects" },
  { href: "/incidents", label: "Incidents" },
  { href: "/search", label: "Search" },
  { href: "/approvals", label: "Approvals" },
  { href: "/integrations", label: "Integrations" },
  { href: "/settings", label: "Settings" },
];

export function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const router = useRouter();
  const me = useApi<User>("/auth/me");
  const config = useApi<AppConfig>("/config");

  async function signOut() {
    await api("/auth/logout", { method: "POST" });
    router.push("/login");
  }

  return (
    <div className="flex min-h-screen flex-col md:flex-row">
      <aside className="border-b bg-slate-950 text-slate-100 md:w-60 md:border-b-0 md:border-r">
        <div className="flex items-center gap-2 px-5 py-4">
          <span aria-hidden className="text-xl">👻</span>
          <span className="text-lg font-semibold tracking-tight">HauntOps</span>
        </div>
        <nav aria-label="Primary" className="flex gap-1 overflow-x-auto px-3 pb-3 md:flex-col md:pb-0">
          {nav.map((item) => {
            const active = item.href === "/" ? pathname === "/" : pathname.startsWith(item.href);
            return (
              <Link
                key={item.href}
                href={item.href}
                aria-current={active ? "page" : undefined}
                className={cn(
                  "rounded-md px-3 py-2 text-sm whitespace-nowrap transition-colors",
                  active ? "bg-slate-800 text-white" : "text-slate-300 hover:bg-slate-900 hover:text-white",
                )}
              >
                {item.label}
              </Link>
            );
          })}
        </nav>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        {config.data?.demoMode && (
          <div role="note" className="border-b border-amber-300 bg-amber-100 px-6 py-2 text-sm text-amber-950">
            <strong>Demo profile.</strong> Sample projects, incidents and any investigation output are{" "}
            <strong>DEMO DATA</strong> or <strong>recorded runs</strong>, not live evidence.
          </div>
        )}
        <header className="flex items-center justify-end gap-3 border-b px-6 py-3 text-sm">
          {me.data && <span className="text-muted-foreground">{me.data.displayName}</span>}
          <Button variant="outline" size="sm" onClick={signOut}>
            Sign out
          </Button>
        </header>
        <main className="mx-auto w-full max-w-6xl flex-1 p-6">{children}</main>
      </div>
    </div>
  );
}
