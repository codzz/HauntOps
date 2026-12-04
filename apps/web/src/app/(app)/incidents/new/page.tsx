"use client";

import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import Link from "next/link";
import { Siren } from "lucide-react";
import { NativeSelect } from "@/components/native-select";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Incident, Project, Service } from "@/lib/types";
import { useApi } from "@/lib/use-api";

function NewIncidentForm() {
  const router = useRouter();
  const preselected = useSearchParams().get("projectId") ?? "";
  const projects = useApi<Project[]>("/projects");
  const [projectId, setProjectId] = useState(preselected);
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [severity, setSeverity] = useState("High");
  const [occurredAt, setOccurredAt] = useState("");
  const [serviceId, setServiceId] = useState("");
  const services = useApi<Service[]>(projectId ? `/projects/${projectId}/services` : null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  if (projects.loading) return <LoadingBlock rows={2} />;
  if (projects.error) return <ErrorBlock message={projects.error} onRetry={projects.reload} />;
  if (projects.data && projects.data.length === 0) {
    return (
      <EmptyBlock
        title="Create a project first"
        description="An incident belongs to a project."
        actionHref="/projects/new"
        actionLabel="Create a project"
      />
    );
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const incident = await api<Incident>("/incidents", {
        method: "POST",
        // datetime-local is the browser's local time; send it as an absolute instant.
        body: JSON.stringify({
          projectId: projectId || null, title, description, severity, serviceId: serviceId || null,
          occurredAt: occurredAt ? new Date(occurredAt).toISOString() : null,
        }),
      });
      router.push(`/incidents/${incident.id}`);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the incident."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);

  return (
    <form onSubmit={submit} noValidate>
      <Card className="gap-0 py-0">
      <CardHeader className="border-b py-4">
        <CardTitle>Describe what happened</CardTitle>
        <CardDescription>Plain words are enough. The investigation reads logs, code and tests in the selected project and says what it could not find.</CardDescription>
      </CardHeader>
      <CardContent className="space-y-5 py-5">
      <div className="grid gap-5 sm:grid-cols-2">
      <div className="space-y-2 sm:col-span-2">
        <Label htmlFor="project">Project</Label>
        <NativeSelect id="project" value={projectId} onChange={(e) => { setProjectId(e.target.value); setServiceId(""); }} aria-invalid={!!field("projectId")}>
          <option value="">Select a project…</option>
          {projects.data?.map((p) => (
            <option key={p.id} value={p.id}>{p.name}</option>
          ))}
        </NativeSelect>
        {field("projectId") && <p className="text-sm text-destructive">{field("projectId")}</p>}
      </div>
      {services.data && services.data.length > 0 && (
        <div className="space-y-2 sm:col-span-2">
          <Label htmlFor="service">Affected service (optional)</Label>
          <NativeSelect id="service" value={serviceId} onChange={(e) => setServiceId(e.target.value)}>
            <option value="">Not sure</option>
            {services.data.map((s) => (
              <option key={s.id} value={s.id}>{s.name}</option>
            ))}
          </NativeSelect>
          {field("serviceId") && <p className="text-sm text-destructive">{field("serviceId")}</p>}
        </div>
      )}
      <div className="space-y-2 sm:col-span-2">
        <Label htmlFor="title">Title</Label>
        <Input id="title" placeholder="For example: checkout returns HTTP 500 after the release" value={title} onChange={(e) => setTitle(e.target.value)} aria-invalid={!!field("title")} />
        {field("title") && <p className="text-sm text-destructive">{field("title")}</p>}
      </div>
      <div className="space-y-2 sm:col-span-2">
        <Label htmlFor="description">What happened?</Label>
        <Textarea id="description" rows={6} className="min-h-32" placeholder="Symptoms, error messages, who noticed it and what changed recently." value={description} onChange={(e) => setDescription(e.target.value)} aria-invalid={!!field("description")} />
        {field("description") && <p className="text-sm text-destructive">{field("description")}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor="occurredAt">When did it start? (optional, your local time)</Label>
        <Input id="occurredAt" type="datetime-local" value={occurredAt} onChange={(e) => setOccurredAt(e.target.value)} aria-invalid={!!field("occurredAt")} />
        <p className="text-xs leading-4 text-muted-foreground">Chooses which logs and changes are investigated. Without it, the 6 hours before now are used.</p>
        {field("occurredAt") && <p className="text-sm text-destructive">{field("occurredAt")}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor="severity">Severity</Label>
        <NativeSelect id="severity" value={severity} onChange={(e) => setSeverity(e.target.value)}>
          <option>Critical</option>
          <option>High</option>
          <option>Medium</option>
          <option>Low</option>
        </NativeSelect>
      </div>
      </div>
      {error && Object.keys(error.fieldErrors).length === 0 && (
        <Alert variant="destructive" role="alert">
          <AlertDescription>{error.message}</AlertDescription>
        </Alert>
      )}
      </CardContent>
      <CardFooter className="justify-end">
        <Link href="/incidents" className={buttonVariants({ variant: "ghost" })}>Cancel</Link>
        <Button type="submit" disabled={busy} className="px-3">
          {busy ? "Creating…" : "Create incident"}
        </Button>
      </CardFooter>
      </Card>
    </form>
  );
}

export default function NewIncidentPage() {
  return (
    <Page crumbs={[{ label: "Incidents", href: "/incidents", icon: Siren }, { label: "Create incident" }]} width="narrow">
      <Suspense fallback={<LoadingBlock rows={2} />}>
        <NewIncidentForm />
      </Suspense>
    </Page>
  );
}
