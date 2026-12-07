"use client";

import Link from "next/link";
import { Suspense, useEffect, useMemo, useRef, useState } from "react";
import { FolderKanban, FunnelX, GitBranch, Plus, Search, Siren } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { Page } from "@/components/page";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { buttonVariants } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { hostInfo } from "@/lib/repository-hosts";
import type { Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useDebouncedValue } from "@/lib/use-debounced-value";
import { useListParams, type ListParamsConfig, type SortDir } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

const initials = (name: string) =>
  name.replace(/\(.*?\)/g, "").split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("") || "?";

function repositoryLabel(p: Project) {
  if (p.repositoryKind === "Local") return "Demo fixture repository";
  if (p.repositoryKind === "GitHub") return p.repositoryUrl?.replace(/^https:\/\/github\.com\//i, "") ?? "GitHub";
  // Other hosts: the path after the server, with the host's name in front, e.g. "GitLab: group/project".
  const host = hostInfo(p.repositoryKind);
  if (host && p.repositoryUrl) {
    const path = decodeURIComponent(new URL(p.repositoryUrl).pathname.slice(1).replace("/_git/", "/"));
    return `${host.label}: ${path}`;
  }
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

type SortKey = "name" | "createdAt";

/** Newest first by default. Name starts A–Z. */
const listConfig: ListParamsConfig<SortKey> = {
  sortKeys: ["name", "createdAt"],
  defaultSort: "createdAt",
  defaultDir: { name: "asc", createdAt: "desc" },
};

const sortItems: { value: string; label: string }[] = [
  { value: "name:asc", label: "Name A–Z" },
  { value: "name:desc", label: "Name Z–A" },
  { value: "createdAt:desc", label: "Newest" },
  { value: "createdAt:asc", label: "Oldest" },
];

const byName = new Intl.Collator(undefined, { sensitivity: "base", numeric: true });

/** Filtering and sorting run here: `/projects` already returns every project the caller can see, unpaged. */
function filterAndSort(projects: Project[], q: string, sort: SortKey, dir: SortDir): Project[] {
  const needle = q.trim().toLocaleLowerCase();
  const matching = needle ? projects.filter((p) => p.name.toLocaleLowerCase().includes(needle)) : projects;
  const sign = dir === "asc" ? 1 : -1;
  return [...matching].sort((a, b) => {
    const primary = sort === "name"
      ? byName.compare(a.name, b.name)
      : Date.parse(a.createdAt) - Date.parse(b.createdAt);
    return primary !== 0 ? sign * primary : a.id < b.id ? -1 : a.id > b.id ? 1 : 0;
  });
}

const crumbs = [{ label: "Projects", icon: FolderKanban }];

function CreateProjectLink() {
  return (
    <Link href="/projects/new" data-slot="button" className={buttonVariants({ className: "px-3" })}>
      <Plus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
      Create project
    </Link>
  );
}

function ProjectsView() {
  const params = useListParams(listConfig);
  const { update } = params;
  const q = params.get("q");
  const { data, error, loading, reload } = useApi<Project[]>("/projects");

  // The filter box keeps its own text and writes `q` to the URL once typing pauses for 300 ms. A `q` change from
  // outside the box (Back, a shared link, the clear action) replaces the text.
  const [text, setText] = useState(q);
  const debounced = useDebouncedValue(text, 300);
  const [seenQ, setSeenQ] = useState(q);
  if (q !== seenQ) {
    setSeenQ(q);
    if (q !== debounced.trim() && q !== text.trim()) setText(q);
  }
  const lastDebounced = useRef(debounced);
  useEffect(() => {
    if (debounced === lastDebounced.current) return;
    lastDebounced.current = debounced;
    const next = debounced.trim();
    if (next !== q) update({ q: next });
  }, [debounced, q, update]);

  const shown = useMemo(() => (data ? filterAndSort(data, q, params.sort, params.dir) : []), [data, q, params.sort, params.dir]);
  const sortValue = `${params.sort}:${params.dir}`;

  return (
    <Page
      crumbs={crumbs}
      extra={data && <span className="ml-1 rounded bg-secondary px-1.5 text-xs font-medium text-muted-foreground tabular-nums">{data.length}</span>}
      actions={<CreateProjectLink />}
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
        <div className="space-y-4">
          {/* Toolbar: the filter input and the sort select share one 32px row. */}
          <div role="search" className="flex flex-wrap items-center gap-2">
            <label className="relative w-full sm:w-64">
              <span className="sr-only">Filter projects by name</span>
              <Search aria-hidden className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input aria-label="Filter projects by name" placeholder="Filter by name" value={text} onChange={(e) => setText(e.target.value)} className="pl-8" />
            </label>
            <Select
              items={sortItems}
              value={sortValue}
              onValueChange={(v) => {
                if (!v) return;
                const [sort, dir] = v.split(":");
                update({ sort, dir });
              }}
            >
              <SelectTrigger aria-label="Sort projects" className="w-auto min-w-32">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {sortItems.map((i) => <SelectItem key={i.value} value={i.value}>{i.label}</SelectItem>)}
              </SelectContent>
            </Select>
          </div>
          {shown.length === 0 ? (
            <EmptyBlock
              title="No projects match this name"
              description="Change the filter text or clear it to see every project."
              actionHref={params.hrefFor({ q: "" })}
              actionLabel="Clear filter"
              actionIcon={FunnelX}
            />
          ) : (
            <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
              {shown.map((p) => (
                <li key={p.id}>
                  <ProjectCard p={p} />
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </Page>
  );
}

export default function ProjectsPage() {
  return (
    <Suspense
      fallback={
        <Page crumbs={crumbs} actions={<CreateProjectLink />}>
          <LoadingBlock />
        </Page>
      }
    >
      <ProjectsView />
    </Suspense>
  );
}
