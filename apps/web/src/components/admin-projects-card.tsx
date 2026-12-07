"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { Crown, Search, Trash2 } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { ConfirmButton } from "@/components/confirm-button";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ApiError, api, apiPage } from "@/lib/api";
import type { AdminProject } from "@/lib/types";

const PAGE = 25;

/**
 * Every project on the installation, for administrators: who owns it, and two fixes for projects without a working
 * owner. Both are recorded in the project's audit trail, where its owners see them.
 */
export function AdminProjectsCard({ meId }: { meId: string }) {
  const [q, setQ] = useState("");
  const [query, setQuery] = useState("");
  const [skip, setSkip] = useState(0);
  const [rows, setRows] = useState<{ total: number; items: AdminProject[] } | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [version, setVersion] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    const params = new URLSearchParams({ skip: String(skip), take: String(PAGE) });
    if (query) params.set("q", query);
    apiPage<AdminProject>(`/admin/projects?${params.toString()}`)
      .then((page) => { if (!cancelled) { setRows(page); setLoadError(null); } })
      .catch((e) => { if (!cancelled) setLoadError(e instanceof Error ? e.message : "Could not load the projects."); });
    return () => { cancelled = true; };
  }, [query, skip, version]);

  async function act(path: string, init: RequestInit) {
    setError(null);
    try {
      await api(path, init);
      setVersion((v) => v + 1);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not change the project.");
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>All projects</CardTitle></CardHeader>
      <CardContent className="space-y-3 text-sm">
        <form className="flex max-w-md gap-2" onSubmit={(e) => { e.preventDefault(); setSkip(0); setQuery(q.trim()); }}>
          <Input aria-label="Search projects by name" placeholder="Search by name" value={q} onChange={(e) => setQ(e.target.value)} />
          <Button type="submit" variant="outline">
            <Search aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Search
          </Button>
        </form>
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
        {loadError && <ErrorBlock message={loadError} onRetry={() => setVersion((v) => v + 1)} />}
        {!rows && !loadError && <LoadingBlock rows={3} />}
        {rows && (
          <>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Project</TableHead>
                  <TableHead>Owners</TableHead>
                  <TableHead className="hidden text-right sm:table-cell">Members</TableHead>
                  <TableHead className="hidden text-right sm:table-cell">Incidents</TableHead>
                  <TableHead className="w-0"><span className="sr-only">Actions</span></TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {rows.items.map((p) => {
                  const mine = p.owners.some((o) => o.id === meId);
                  return (
                    <TableRow key={p.id}>
                      <TableCell>
                        <span className="flex items-center gap-2">
                          {mine ? <Link href={`/projects/${p.id}`} className="font-medium hover:underline">{p.name}</Link> : <span className="font-medium">{p.name}</span>}
                          <OriginBadge origin={p.origin} />
                        </span>
                      </TableCell>
                      <TableCell className={p.owners.length === 0 ? "text-destructive" : undefined}>
                        {p.owners.length === 0 ? "No owner" : p.owners.map((o) => o.displayName).join(", ")}
                      </TableCell>
                      <TableCell className="hidden text-right tabular-nums sm:table-cell">{p.memberCount}</TableCell>
                      <TableCell className="hidden text-right tabular-nums sm:table-cell">{p.incidentCount}</TableCell>
                      <TableCell>
                        <span className="flex justify-end gap-1">
                          {!mine && (
                            <Button variant="ghost" size="sm" aria-label={`Make me an owner of ${p.name}`}
                                    onClick={() => void act(`/admin/projects/${p.id}/owners`, { method: "POST", body: JSON.stringify({ userId: meId }) })}>
                              <Crown aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                              Make me owner
                            </Button>
                          )}
                          <ConfirmButton size="sm" variant="ghost"
                                         title={`Delete ${p.name}?`}
                                         description="The project and everything in it (incidents, investigations, logs, integrations) is deleted for everyone. This cannot be undone."
                                         confirmLabel="Delete project"
                                         confirmIcon={<Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
                                         onConfirm={() => void act(`/admin/projects/${p.id}`, { method: "DELETE" })}>
                            <Trash2 aria-hidden data-icon="inline-start" strokeWidth={1.75} />
                            Delete
                          </ConfirmButton>
                        </span>
                      </TableCell>
                    </TableRow>
                  );
                })}
                {rows.items.length === 0 && (
                  <TableRow><TableCell colSpan={5} className="text-muted-foreground">No projects{query ? ` match “${query}”` : ""}.</TableCell></TableRow>
                )}
              </TableBody>
            </Table>
            {rows.total > PAGE && (
              <div className="flex items-center justify-between text-muted-foreground">
                <span>{skip + 1}–{Math.min(skip + PAGE, rows.total)} of {rows.total}</span>
                <span className="flex gap-2">
                  <Button variant="outline" size="sm" disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - PAGE))}>Previous</Button>
                  <Button variant="outline" size="sm" disabled={skip + PAGE >= rows.total} onClick={() => setSkip(skip + PAGE)}>Next</Button>
                </span>
              </div>
            )}
          </>
        )}
      </CardContent>
    </Card>
  );
}
