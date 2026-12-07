"use client";

import { useState } from "react";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { formatCost } from "@/lib/model-presets";
import type { UsageNumbers, UsageReport } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const WINDOWS = [7, 30, 90] as const;
const number = new Intl.NumberFormat();

/** "$1.23", "$1.23 + 2 calls with unknown cost" or "cost unknown". */
export function costText(n: UsageNumbers): string {
  const unknown = n.callsWithoutCost > 0 && n.cost !== null
    ? ` + ${n.callsWithoutCost} call${n.callsWithoutCost === 1 ? "" : "s"} with unknown cost` : "";
  return `${formatCost(n.cost)}${unknown}`;
}

interface Props {
  /** Null for the whole installation (administrators); otherwise one project (its members). */
  projectId: string | null;
}

/** Model calls, tokens and cost from investigations. Cost needs prices on the model; without them it is shown as unknown. */
export function ModelUsageCard({ projectId }: Props) {
  const [days, setDays] = useState<number>(30);
  const path = projectId ? `/projects/${projectId}/model/usage?days=${days}` : `/admin/model/usage?days=${days}`;
  const usage = useApi<UsageReport>(path);
  const r = usage.data;
  return (
    <Card>
      <CardHeader>
        <CardTitle>Model usage</CardTitle>
        <CardDescription>
          Live model calls made by investigations{projectId ? " in this project" : ""}. Replayed runs cost nothing and are not counted.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-4 text-sm">
        <ToggleGroup aria-label="Period" variant="outline" size="sm" spacing={0} value={[String(days)]}
                     onValueChange={(v: string[]) => v[0] && setDays(Number(v[0]))}>
          {WINDOWS.map((d) => <ToggleGroupItem key={d} value={String(d)} className="px-3">{d} days</ToggleGroupItem>)}
        </ToggleGroup>
        {usage.loading && !r && <LoadingBlock rows={2} />}
        {usage.error && <ErrorBlock message={usage.error} onRetry={usage.reload} />}
        {r && r.totals.calls === 0 && <p className="text-muted-foreground">No live model calls in the last {r.days} days.</p>}
        {r && r.totals.calls > 0 && (
          <>
            <p role="status">
              <span className="font-medium">{number.format(r.totals.calls)} call{r.totals.calls === 1 ? "" : "s"}</span>
              {" · "}{number.format(r.totals.inputTokens)} input and {number.format(r.totals.outputTokens)} output tokens
              {" · "}<span className="font-medium">{costText(r.totals)}</span>
            </p>
            <Table aria-label="Usage by model">
              <TableHeader>
                <TableRow><TableHead>Model</TableHead><TableHead className="text-right">Calls</TableHead>
                  <TableHead className="text-right">Tokens (in / out)</TableHead><TableHead className="text-right">Cost</TableHead></TableRow>
              </TableHeader>
              <TableBody>
                {r.byModel.map((m) => (
                  <TableRow key={`${m.provider}/${m.model}/${m.profileName ?? ""}`}>
                    <TableCell>{m.profileName ?? "Installation model"} <span className="text-muted-foreground">({m.model})</span></TableCell>
                    <TableCell className="text-right">{number.format(m.calls)}</TableCell>
                    <TableCell className="text-right">{number.format(m.inputTokens)} / {number.format(m.outputTokens)}</TableCell>
                    <TableCell className="text-right">{costText(m)}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            {!projectId && r.byProject.length > 0 && (
              <Table aria-label="Usage by project">
                <TableHeader>
                  <TableRow><TableHead>Project</TableHead><TableHead className="text-right">Calls</TableHead>
                    <TableHead className="text-right">Cost</TableHead></TableRow>
                </TableHeader>
                <TableBody>
                  {r.byProject.map((p) => (
                    <TableRow key={p.projectId}>
                      <TableCell>{p.projectName}</TableCell>
                      <TableCell className="text-right">{number.format(p.calls)}</TableCell>
                      <TableCell className="text-right">{costText(p)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
          </>
        )}
      </CardContent>
    </Card>
  );
}
