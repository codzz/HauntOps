"use client";

import { useState } from "react";
import { ErrorBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ApiError, api } from "@/lib/api";
import type { ModelProfileName, Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const INSTALLATION = "installation";

interface Props {
  project: Project;
  onChanged: () => void;
}

/**
 * The model this project's investigations use. Owners choose among the models an administrator added (names only);
 * other members see the choice.
 */
export function ProjectModelCard({ project, onChanged }: Props) {
  const isOwner = project.myRole === "Owner";
  const names = useApi<ModelProfileName[]>(isOwner ? "/model/profiles" : null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const current = project.modelProfileId ?? INSTALLATION;

  async function choose(value: string) {
    if (value === current) return;
    setBusy(true);
    setError(null);
    try {
      await api(`/projects/${project.id}/model`, { method: "PUT", body: JSON.stringify({ profileId: value === INSTALLATION ? null : value }) });
      onChanged();
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
      names.reload();
    } finally {
      setBusy(false);
    }
  }

  const listed = (names.data ?? []).map((n) => ({ value: n.id, label: n.name }));
  // Until the names load, the current choice is still shown by name.
  const currentMissing = project.modelProfileId && !listed.some((o) => o.value === project.modelProfileId)
    ? [{ value: project.modelProfileId, label: project.modelProfileName ?? "Chosen model" }] : [];
  const options = [{ value: INSTALLATION, label: "Installation model" }, ...currentMissing, ...listed];
  return (
    <Card>
      <CardHeader>
        <CardTitle>AI model</CardTitle>
        <CardDescription>
          The model triage uses for this project&apos;s investigations. If it cannot answer, the installation&apos;s fallback models are tried.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3 text-sm">
        {!isOwner && <p>{project.modelProfileName ?? "Installation model"}</p>}
        {isOwner && names.error && <ErrorBlock message={names.error} onRetry={names.reload} />}
        {isOwner && (
          <div className="space-y-2">
            <Label htmlFor="project-model">Model</Label>
            <Select items={options} value={current} disabled={busy || names.loading} onValueChange={(v) => { if (v) void choose(v); }}>
              <SelectTrigger id="project-model" className="w-72 max-w-full"><SelectValue /></SelectTrigger>
              <SelectContent>{options.map((o) => <SelectItem key={o.value} value={o.value}>{o.label}</SelectItem>)}</SelectContent>
            </Select>
            {names.data && names.data.length === 0 && (
              <p className="text-xs text-muted-foreground">An administrator has not added other models yet.</p>
            )}
          </div>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
