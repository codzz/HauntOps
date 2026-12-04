"use client";

import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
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

/** The project's append-only audit trail (owners only). Entries cannot be changed or deleted, even in the database. */
export function AuditCard({ projectId }: { projectId: string }) {
  const { data, error, loading, reload } = useApi<AuditEntry[]>(`/projects/${projectId}/audit`);
  return (
    <Card>
      <CardHeader><CardTitle>Audit trail</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm">
        <p className="text-muted-foreground">Approvals, executed actions and credential changes, newest first. This record is append-only.</p>
        {loading && !data && <LoadingBlock rows={1} />}
        {error && <ErrorBlock message={error} onRetry={reload} />}
        {data && data.length === 0 && <p className="text-muted-foreground">Nothing recorded yet.</p>}
        {data && data.length > 0 && (
          <ol aria-label="Audit trail" className="divide-y rounded-lg border">
            {data.map((a) => (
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
        )}
      </CardContent>
    </Card>
  );
}
