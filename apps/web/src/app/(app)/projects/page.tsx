"use client";

import Link from "next/link";
import { FolderKanban, GitBranch, Plus, Siren } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { buttonVariants } from "@/components/ui/button";
import type { Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { cn } from "@/lib/utils";

const initials = (name: string) =>
  name.replace(/\(.*?\)/g, "").split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("") || "?";

function repositoryLabel(p: Project) {
  if (p.repositoryKind === "Local") return "Demo fixture repository";
  if (p.repositoryKind === "GitHub") return p.repositoryUrl?.replace(/^https:\/\/github\.com\//i, "") ?? "GitHub";
  return p.repositoryUrl ? "Repository not readable" : "No repository";
}

function ProjectCard({ p }: { p: Project }) {
  return (
    <Link
      href={`/projects/${p.id}`}
      className="group flex h-full flex-col rounded-lg border bg-card transition-colors outline-none hover:border-foreground/20 hover:bg-accent/30 focus-visible:ring-2 focus-visible:ring-ring/50"
    >
      <div className="flex items-start gap-3 p-4">
        <span aria-hidden className="grid size-9 shrink-0 place-items-center rounded-md border bg-secondary text-xs font-semibold">
          {initials(p.name)}
        </span>
        <div className="min-w-0 flex-1 space-y-1">
          <p className="truncate text-sm font-semibold">{p.name}</p>
          <p className="line-clamp-2 min-h-10 text-muted-foreground">{p.description || "No description."}</p>
        </div>
      </div>
      <div className="mt-auto flex flex-wrap items-center gap-x-4 gap-y-1.5 border-t px-4 py-2.5 text-xs text-muted-foreground">
        <span className="flex items-center gap-1.5" title="Default branch">
          <GitBranch aria-hidden className="size-3.5" strokeWidth={1.75} />
          {repositoryLabel(p)} · {p.defaultBranch}
        </span>
        <span className={cn("flex items-center gap-1.5", p.openIncidents > 0 && "text-foreground")}>
          <Siren aria-hidden className="size-3.5" strokeWidth={1.75} />
          {p.openIncidents} open
        </span>
        <span className="flex flex-wrap items-center gap-1">
          {p.languages.length > 0 ? (
            <>
              <span className="sr-only">Languages:</span>
              {p.languages.map((l) => (
                <span key={l} className="rounded border bg-background px-1.5 py-px text-[11px] font-medium text-foreground">{l}</span>
              ))}
            </>
          ) : (
            "Languages not discovered"
          )}
        </span>
        <OriginBadge origin={p.origin} className="ml-auto h-5 text-[10px]" />
      </div>
    </Link>
  );
}

export default function ProjectsPage() {
  const { data, error, loading, reload } = useApi<Project[]>("/projects");

  return (
    <Page
      crumbs={[{ label: "Projects", icon: FolderKanban }]}
      extra={data && <span className="ml-1 rounded bg-secondary px-1.5 text-xs font-medium text-muted-foreground tabular-nums">{data.length}</span>}
      actions={
        <Link href="/projects/new" data-slot="button" className={buttonVariants({ className: "px-3" })}>
          <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Create project
        </Link>
      }
    >
      {loading && !data && <LoadingBlock />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <EmptyBlock
          title="No projects yet"
          description="A project groups a repository, its services and its incidents."
          actionHref="/projects/new"
          actionLabel="Create a project"
          actionIcon={Plus}
        />
      )}
      {data && data.length > 0 && (
        <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
          {data.map((p) => (
            <li key={p.id}>
              <ProjectCard p={p} />
            </li>
          ))}
        </ul>
      )}
    </Page>
  );
}
