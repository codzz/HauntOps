"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useCallback, useEffect, useRef, useState } from "react";
import { Bell, BellRing, CheckCheck } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { api } from "@/lib/api";
import type { NotificationList } from "@/lib/types";
import { cn } from "@/lib/utils";

const POLL_MS = 30_000;
const time = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });

type Permission = "default" | "granted" | "denied" | "unsupported";

function permissionNow(): Permission {
  return typeof window === "undefined" || !("Notification" in window) ? "unsupported" : Notification.permission;
}

/**
 * Notifications for the signed-in user: finished or failed investigations, approvals waiting and, for administrators,
 * jobs that used all their attempts. Checked every 30 seconds. With the browser's permission, a new one also raises a
 * browser notification while HauntOps is open in a tab.
 */
export function NotificationBell({ side = "bottom", align = "end" }: { side?: "bottom" | "top" | "right"; align?: "start" | "end" } = {}) {
  const router = useRouter();
  const [data, setData] = useState<NotificationList | null>(null);
  const [open, setOpen] = useState(false);
  // Read once when the bell is created; the popover that uses it is closed during server rendering.
  const [permission, setPermission] = useState<Permission>(permissionNow);
  const seen = useRef<Set<string> | null>(null);

  const apply = useCallback((next: NotificationList) => {
    setData(next);
    const known = seen.current;
    // Browser notifications only for items that arrived after the page loaded, and only while the tab is in the background.
    if (known !== null && permissionNow() === "granted" && document.hidden) {
      for (const n of next.items.filter((i) => !i.readAt && !known.has(i.id))) {
        const shown = new Notification(n.title, { body: n.body, tag: n.id });
        shown.onclick = () => { window.focus(); router.push(n.link); shown.close(); };
      }
    }
    seen.current = new Set([...(known ?? []), ...next.items.map((i) => i.id)]);
  }, [router]);

  // A failed check is retried on the next poll; the bell keeps its last state.
  const load = useCallback(() => api<NotificationList>("/notifications", undefined, { background: true }).then(apply).catch(() => undefined), [apply]);

  useEffect(() => {
    void load();
    const timer = window.setInterval(() => void load(), POLL_MS);
    return () => window.clearInterval(timer);
  }, [load]);

  async function markRead(ids: string[] | "all") {
    await api("/notifications/read", { method: "POST", body: JSON.stringify(ids === "all" ? { all: true } : { ids }) }).catch(() => undefined);
    await load();
  }

  async function askPermission() {
    if (!("Notification" in window)) return;
    setPermission(await Notification.requestPermission());
  }

  const unread = data?.unread ?? 0;
  return (
    <Popover open={open} onOpenChange={(next) => { setOpen(next); if (next) void load(); }}>
      <PopoverTrigger
        aria-label={unread > 0 ? `Notifications, ${unread} unread` : "Notifications"}
        render={<Button variant="ghost" size="icon-sm" className="relative" />}
      >
        {unread > 0 ? <BellRing aria-hidden strokeWidth={1.75} /> : <Bell aria-hidden strokeWidth={1.75} />}
        {unread > 0 && (
          <span aria-hidden className="absolute -top-0.5 -right-0.5 grid h-4 min-w-4 place-items-center rounded-full bg-primary px-1 text-[10px] font-semibold text-primary-foreground tabular-nums">
            {unread > 99 ? "99+" : unread}
          </span>
        )}
      </PopoverTrigger>
      <PopoverContent side={side} align={align} className="w-96 max-w-[calc(100vw-1rem)] p-0">
        <div className="flex items-center justify-between gap-2 border-b px-3 py-2">
          <h2 className="text-sm font-semibold">Notifications</h2>
          {unread > 0 && (
            <Button variant="ghost" size="sm" onClick={() => void markRead("all")}>
              <CheckCheck aria-hidden data-icon="inline-start" strokeWidth={1.75} />Mark all read
            </Button>
          )}
        </div>
        {data && data.items.length === 0 && <p className="px-3 py-6 text-center text-sm text-muted-foreground">Nothing yet.</p>}
        {data && data.items.length > 0 && (
          <ul aria-label="Notifications" className="max-h-96 divide-y overflow-y-auto">
            {data.items.map((n) => (
              <li key={n.id} className={cn("px-3 py-2 text-sm", !n.readAt && "bg-accent/40")}>
                <Link href={n.link} className="block font-medium underline-offset-2 hover:underline"
                      onClick={() => { setOpen(false); if (!n.readAt) void markRead([n.id]); }}>
                  {n.title}
                </Link>
                <p className="text-xs text-muted-foreground">{n.body}</p>
                <p className="mt-0.5 flex items-center gap-2 text-xs text-muted-foreground">
                  <time dateTime={n.createdAt}>{time.format(new Date(n.createdAt))}</time>
                  {!n.readAt && (
                    <button type="button" className="underline-offset-2 hover:underline" onClick={() => void markRead([n.id])}>
                      Mark read<span className="sr-only">: {n.title}</span>
                    </button>
                  )}
                </p>
              </li>
            ))}
          </ul>
        )}
        {permission === "default" && (
          <div className="border-t px-3 py-2">
            <Button variant="outline" size="sm" onClick={() => void askPermission()}>Show browser notifications</Button>
          </div>
        )}
        {permission === "denied" && (
          <p className="border-t px-3 py-2 text-xs text-muted-foreground">Browser notifications are blocked for this site in your browser settings.</p>
        )}
      </PopoverContent>
    </Popover>
  );
}
