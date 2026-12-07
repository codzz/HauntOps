"use client";

import { useState } from "react";
import { ExportLinks } from "@/components/export-links";
import { LoadMoreFooter } from "@/components/list-controls";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { api } from "@/lib/api";
import { useApi } from "@/lib/use-api";

interface AuditEntry {
  id: number;
  actorEmail: string | null;
  action: string;
  targetType: string;
  targetId: string | null;
  details: Record<string, unknown>;
  createdAt: string;
}

/**
 * Entries per audit request. Matches the fixed `Take(100)` in `Audit.cs`: a shorter page means the start of the
 * trail was reached. The API returns no total, so the card counts what it has loaded.
 */
const AUDIT_PAGE_SIZE = 100;

interface OlderPages {
  /** The project these pages belong to; pages for another project are ignored. */
  projectId: string;
  entries: AuditEntry[];
  reachedStart: boolean;
}

/**
 * An append-only audit trail: a project's (owners only), or with `installation` the events outside any project
 * (administrators only). Entries cannot be changed or deleted, even in the database.
 */
export function AuditCard({ projectId, installation = false }: { projectId?: string; installation?: boolean }) {
  const base = installation ? "/admin/audit" : `/projects/${projectId}/audit`;
  const scope = projectId ?? "installation";
  const { data, error, loading, reload } = useApi<AuditEntry[]>(base);
  const [older, setOlder] = useState<OlderPages | null>(null);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [olderError, setOlderError] = useState<{ projectId: string; message: string } | null>(null);
  const current = older?.projectId === scope ? older : null;

  // Merged by id, newest first, so a page that overlaps the one before adds no duplicate.
  const byId = new Map<number, AuditEntry>();
  for (const entry of [...(data ?? []), ...(current?.entries ?? [])]) byId.set(entry.id, entry);
  const entries = [...byId.values()].sort((a, b) => b.id - a.id);
  const reachedStart = (data !== null && data.length < AUDIT_PAGE_SIZE) || (current?.reachedStart ?? false);

  async function loadOlder() {
    const smallest = entries.at(-1)?.id;
    if (smallest === undefined) return;
    setLoadingOlder(true);
    setOlderError(null);
    try {
      const page = await api<AuditEntry[]>(`${base}?beforeId=${smallest}`);
      setOlder((prev) => ({
        projectId: scope,
        entries: [...(prev?.projectId === scope ? prev.entries : []), ...page],
        reachedStart: page.length < AUDIT_PAGE_SIZE,
      }));
    } catch (e) {
      setOlderError({ projectId: scope, message: e instanceof Error ? e.message : "Could not load older events." });
    } finally {
      setLoadingOlder(false);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          {installation ? "Installation audit trail" : "Audit trail"}
          <span className="ml-auto"><ExportLinks what={installation ? "installation audit trail" : "audit trail"} href={(f) => `/api/v1${base}/export?format=${f}`} /></span>
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p className="text-muted-foreground">
          {installation
            ? "Sign-ins, users, model settings and deleted projects, newest first. This record is append-only."
            : "Project changes, members, incidents, investigations, approvals and credential changes, newest first. This record is append-only."}
        </p>
        {loading && !data && <LoadingBlock rows={1} />}
        {error && <ErrorBlock message={error} onRetry={reload} />}
        {data && entries.length === 0 && <p className="text-muted-foreground">Nothing recorded yet.</p>}
        {data && entries.length > 0 && (
          <div className="rounded-lg border">
            <ol aria-label={installation ? "Installation audit trail" : "Audit trail"} className="divide-y">
              {entries.map((a) => (
                <li key={a.id} className="space-y-0.5 p-3">
                  <p>
                    <code>{a.action}</code> on {a.targetType} <span className="text-muted-foreground">by {a.actorEmail ?? "system"}</span>
                  </p>
                  <p className="text-xs text-muted-foreground">
                    {new Date(a.createdAt).toLocaleString()}
                    {Object.keys(a.details).length > 0 && <> · {JSON.stringify(a.details)}</>}
                  </p>
                </li>
              ))}
            </ol>
            <LoadMoreFooter
              countText={`${entries.length} ${entries.length === 1 ? "event" : "events"} loaded`}
              hasMore={!reachedStart}
              onLoadMore={() => void loadOlder()}
              loading={loadingOlder}
              label="Load older events"
              doneText="Start of the audit trail."
            />
          </div>
        )}
        {olderError?.projectId === scope && <ErrorBlock message={olderError.message} onRetry={() => void loadOlder()} />}
      </CardContent>
    </Card>
  );
}
