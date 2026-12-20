"use client";

import Link from "next/link";
import { Suspense, useEffect, useMemo, useRef, useState } from "react";
import { FunnelX, GitBranch, Plus, Search } from "lucide-react";
import { OriginBadge } from "@/components/badges";
import { CountPill, Page } from "@/components/page";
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

function initials(name: string) {
  return name.split(/\s+/).filter((w) => /^[A-Za-z0-9]/.test(w)).slice(0, 2).map((w) => w[0]!.toUpperCase()).join("") || "?";
}

/** A project as a card: name and description on top, a rule, then repository, languages and the open count. */
function ProjectCard({ p }: { p: Project }) {
  return (
    <Link
      href={`/projects/${p.id}`}
      className="group flex h-full flex-col overflow-hidden rounded-card border bg-card transition-colors outline-none hover:border-input hover:bg-muted/30 focus-visible:ring-2 focus-visible:ring-ring motion-reduce:transition-none"
    >
      <span className="flex items-start gap-3 px-5 pt-4 pb-3.5">
        <span aria-hidden className="grid size-9 shrink-0 place-items-center rounded-lg bg-primary-soft text-[13px] font-bold text-primary">
          {initials(p.name)}
        </span>
        <span className="min-w-0 flex-1">
          <span className="flex min-w-0 items-center gap-2">
            <span className="truncate text-base font-bold tracking-[-0.01em] underline-offset-4 group-hover:underline">{p.name}</span>
          </span>
          <span className="mt-0.5 line-clamp-2 text-[13px] text-muted-foreground">{p.description || "No description."}</span>
        </span>
      </span>
      <span className="mt-auto grid grid-cols-[minmax(0,1fr)_auto] items-end gap-4 border-t px-5 py-3.5">
        <span className="min-w-0 space-y-1 text-xs leading-5 text-muted-foreground">
          <span className="flex min-w-0 items-center gap-1.5 [overflow-wrap:anywhere]" title="Repository and default branch">
            <GitBranch aria-hidden className="size-3.5 shrink-0" strokeWidth={1.75} />
            <span className="truncate">{repositoryLabel(p)} · {p.defaultBranch}</span>
          </span>
          <span className="flex items-center gap-2">
            <span className="truncate">
              {p.languages.length > 0 ? (
                <>
                  <span className="sr-only">Languages: </span>
                  {p.languages.join(", ")}
                </>
              ) : (
                "Languages not discovered"
              )}
            </span>
            <OriginBadge origin={p.origin} className="shrink-0" />
          </span>
        </span>
        <span className="text-right">
          <span className={cn("block text-2xl leading-7 font-bold tabular-nums", p.openIncidents === 0 && "text-muted-foreground")}>{p.openIncidents}</span>
          <span className="block text-xs text-muted-foreground">open</span>
        </span>
      </span>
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

const crumbs = [{ label: "Projects" }];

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
      extra={data && <CountPill>{data.length}</CountPill>}
      description="Each project brings a repository, its services and its incidents together."
      actions={<CreateProjectLink />}
    >
      {loading && !data && <LoadingBlock rows={2} rowClassName="h-32 w-full rounded-card" />}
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
          <div role="search" aria-label="Filter projects" className="flex flex-wrap items-center gap-2">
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
            <ul className="grid gap-5 md:grid-cols-2 xl:grid-cols-3">
              {shown.map((p) => (
                <li key={p.id} className="min-w-0">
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
