"use client";

import { useRouter, useSearchParams } from "next/navigation";
import { Suspense, useEffect, useState } from "react";
import Link from "next/link";
import { Plus } from "lucide-react";
import { SeverityLabel } from "@/components/badges";
import { DateTimeField } from "@/components/date-time-field";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardFooter, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Incident, Project, Service, Severity } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const DRAFT_KEY = "hauntops-incident-draft";
interface Draft { title: string; description: string }

function readDraft(): Draft {
  if (typeof window === "undefined") return { title: "", description: "" };
  try {
    const d = JSON.parse(sessionStorage.getItem(DRAFT_KEY) ?? "null") as Partial<Draft> | null;
    return { title: typeof d?.title === "string" ? d.title : "", description: typeof d?.description === "string" ? d.description : "" };
  } catch {
    return { title: "", description: "" };
  }
}

function writeDraft(d: Draft | null): void {
  try {
    if (!d || (!d.title && !d.description)) sessionStorage.removeItem(DRAFT_KEY);
    else sessionStorage.setItem(DRAFT_KEY, JSON.stringify(d));
  } catch {
    // Storage unavailable: no draft, nothing else changes.
  }
}

const severityItems = (["Critical", "High", "Medium", "Low"] as const).map((s) => ({ value: s, label: s }));

function NewIncidentForm() {
  const router = useRouter();
  const preselected = useSearchParams().get("projectId") ?? "";
  const projects = useApi<Project[]>("/projects");
  const [chosenProjectId, setProjectId] = useState(preselected);
  // With access to one project there is nothing to choose: it is selected until the user picks otherwise.
  const projectId = chosenProjectId || (projects.data?.length === 1 ? projects.data[0]!.id : "");
  // A draft survives a reload or an expired session (sign in again returns here), and is cleared once created.
  const [title, setTitle] = useState(() => readDraft().title);
  const [description, setDescription] = useState(() => readDraft().description);
  useEffect(() => { writeDraft({ title, description }); }, [title, description]);
  const [severity, setSeverity] = useState<Severity>("High");
  const [occurredAt, setOccurredAt] = useState("");
  const [occurredAtError, setOccurredAtError] = useState<string | null>(null);
  const [serviceId, setServiceId] = useState("");
  const services = useApi<Service[]>(projectId ? `/projects/${projectId}/services` : null);
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const projectItems = (projects.data ?? []).map((p) => ({ value: p.id, label: p.name }));
  const serviceItems = [{ value: null as string | null, label: "Not sure" }, ...(services.data ?? []).map((s) => ({ value: s.id as string | null, label: s.name }))];

  if (projects.loading) return <LoadingBlock rows={2} />;
  if (projects.error) return <ErrorBlock message={projects.error} onRetry={projects.reload} />;
  if (projects.data && projects.data.length === 0) {
    return (
      <EmptyBlock
        title="Create a project first"
        description="An incident belongs to a project."
        actionHref="/projects/new"
        actionLabel="Create a project"
        actionIcon={Plus}
      />
    );
  }

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    if (occurredAtError) return;
    setBusy(true);
    setError(null);
    try {
      const incident = await api<Incident>("/incidents", {
        method: "POST",
        // occurredAt is an offset-free "YYYY-MM-DDTHH:MM" string, which new Date() parses as the browser's local
        // time; send it as an absolute instant.
        body: JSON.stringify({
          projectId: projectId || null, title, description, severity, serviceId: serviceId || null,
          occurredAt: occurredAt ? new Date(occurredAt).toISOString() : null,
        }),
      });
      writeDraft(null);
      router.push(`/incidents/${incident.id}`);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the incident."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);
  const chosen = projects.data?.find((p) => p.id === projectId) ?? null;
  const hasServices = !!services.data && services.data.length > 0;

  return (
    <div className="grid items-start gap-6 xl:grid-cols-[minmax(0,1fr)_18rem]">
    <form onSubmit={submit} noValidate className="min-w-0">
      <Card className="gap-0 py-0">
      <CardHeader className="border-b py-4">
        <CardTitle>Describe what happened</CardTitle>
        <CardDescription>The investigation reads the project&apos;s logs, code and tests.</CardDescription>
      </CardHeader>
      <CardContent className="space-y-5 py-5">
      {/* Short choices share a row; the free-text fields that need room span both columns. */}
      <div className="grid gap-x-4 gap-y-5 sm:grid-cols-2">
      <div className="space-y-2">
        <Label htmlFor="project">Project</Label>
        <Select items={projectItems} value={projectId || null} onValueChange={(v) => { setProjectId(v ?? ""); setServiceId(""); }}>
          <SelectTrigger id="project" aria-invalid={!!field("projectId")}>
            <SelectValue placeholder="Select a project…" />
          </SelectTrigger>
          <SelectContent>
            {projectItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
          </SelectContent>
        </Select>
        {field("projectId") && <p className="text-sm text-destructive">{field("projectId")}</p>}
      </div>
      <div className="space-y-2">
        <Label htmlFor="severity">Severity</Label>
        <Select items={severityItems} value={severity} onValueChange={(v) => { if (v) setSeverity(v); }}>
          <SelectTrigger id="severity">
            <SelectValue>{(v: Severity) => <SeverityLabel severity={v} />}</SelectValue>
          </SelectTrigger>
          <SelectContent>
            {severityItems.map((i) => (
              <SelectItem key={i.value} value={i.value}><SeverityLabel severity={i.value} /></SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>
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
      {hasServices && (
        <div className="space-y-2">
          <Label htmlFor="service">Affected service (optional)</Label>
          <Select items={serviceItems} value={serviceId || null} onValueChange={(v) => setServiceId(v ?? "")}>
            <SelectTrigger id="service" aria-invalid={!!field("serviceId")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {serviceItems.map((i) => <SelectItem key={i.value ?? "none"} value={i.value}>{i.label}</SelectItem>)}
            </SelectContent>
          </Select>
          {field("serviceId") && <p className="text-sm text-destructive">{field("serviceId")}</p>}
        </div>
      )}
      <div className="space-y-2">
        <Label htmlFor="occurredAt">When did it start? (optional, your local time)</Label>
        <DateTimeField
          id="occurredAt"
          value={occurredAt}
          onChange={({ value, error: partError }) => { setOccurredAt(value); setOccurredAtError(partError); }}
          invalid={!!(occurredAtError || field("occurredAt"))}
        />
        <p className="text-xs leading-4 text-muted-foreground">Chooses which logs and changes are investigated. Without it, the 6 hours before now are used.</p>
        {(occurredAtError ?? field("occurredAt")) && <p className="text-sm text-destructive">{occurredAtError ?? field("occurredAt")}</p>}
      </div>
      </div>
      {error && Object.keys(error.fieldErrors).length === 0 && (
        <Alert variant="destructive" role="alert">
          <AlertDescription>{error.message}</AlertDescription>
        </Alert>
      )}
      </CardContent>
      <CardFooter className="justify-end">
        <Link href="/incidents" data-slot="button" className={buttonVariants({ variant: "ghost" })}>Cancel</Link>
        <Button type="submit" disabled={busy} className="px-3">
          <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {busy ? "Creating…" : "Create incident"}
        </Button>
      </CardFooter>
      </Card>
    </form>
    <NextSteps project={chosen} />
    </div>
  );
}

/** Beside the form on wide screens, under it on narrow ones: what creating the incident sets in motion. */
function NextSteps({ project }: { project: Project | null }) {
  const start = !project
    ? "Choose a project to see whether it investigates new incidents on its own."
    : project.autoInvestigate
      ? `${project.name} investigates new incidents on its own, so an investigation starts right away unless ${project.autoInvestigateLimit} automatic ${project.autoInvestigateLimit === 1 ? "one is" : "ones are"} already queued or running.`
      : "Start the investigation from the incident page. This project does not investigate new incidents on its own.";
  const steps = [
    start,
    "Follow each stage live: what it examined, what it found and what it could not check.",
    "Nothing is sent to Slack or Jira until a project owner approves it.",
  ];
  return (
    <aside aria-label="What happens next" className="rounded-card border bg-muted/40 p-5 text-sm xl:sticky xl:top-20">
      <h2 className="font-semibold">What happens next</h2>
      <ol className="mt-3 space-y-3">
        {steps.map((text, i) => (
          <li key={i} className="flex gap-3">
            <span aria-hidden className="figures flex size-5 shrink-0 items-center justify-center rounded-full border bg-background text-xs text-muted-foreground">{i + 1}</span>
            <span className="leading-5 text-muted-foreground">{text}</span>
          </li>
        ))}
      </ol>
    </aside>
  );
}

export default function NewIncidentPage() {
  return (
    <Page crumbs={[{ label: "Incidents", href: "/incidents" }, { label: "Create incident" }]} width="default">
      <Suspense fallback={<LoadingBlock rows={2} />}>
        <NewIncidentForm />
      </Suspense>
    </Page>
  );
}
