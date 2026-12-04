"use client";

import Link from "next/link";
import { OriginBadge } from "@/components/badges";
import { EmptyBlock, ErrorBlock, LoadingBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function ProjectsPage() {
  const { data, error, loading, reload } = useApi<Project[]>("/projects");

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <h1 className="text-2xl font-semibold tracking-tight">Projects</h1>
        <Link href="/projects/new">
          <Button>Create project</Button>
        </Link>
      </div>

      {loading && <LoadingBlock />}
      {error && <ErrorBlock message={error} onRetry={reload} />}
      {data && data.length === 0 && (
        <EmptyBlock
          title="No projects yet"
          description="A project groups a repository, its services and its incidents."
          actionHref="/projects/new"
          actionLabel="Create a project"
        />
      )}
      {data && data.length > 0 && (
        <ul className="grid gap-4 md:grid-cols-2">
          {data.map((p) => (
            <li key={p.id}>
              <Link href={`/projects/${p.id}`}>
                <Card className="h-full transition-colors hover:bg-muted/50">
                  <CardHeader>
                    <CardTitle className="flex flex-wrap items-center gap-2">
                      {p.name} <OriginBadge origin={p.origin} />
                    </CardTitle>
                  </CardHeader>
                  <CardContent className="space-y-1 text-sm text-muted-foreground">
                    {p.description && <p>{p.description}</p>}
                    <p>Branch: {p.defaultBranch}</p>
                    <p>{p.repositoryUrl ? "Repository: " + p.repositoryUrl : "Repository: not connected"}</p>
                    <p>Languages: {p.languages.length > 0 ? p.languages.join(", ") : "not discovered yet"}</p>
                    <p>Open incidents: {p.openIncidents}</p>
                  </CardContent>
                </Card>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
