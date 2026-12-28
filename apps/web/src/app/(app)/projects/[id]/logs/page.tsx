"use client";

import { Suspense, useState } from "react";
import { useParams } from "next/navigation";
import { LogFilters } from "@/components/log-filters";
import { LogResults } from "@/components/log-results";
import { Page } from "@/components/page";
import { LoadingBlock } from "@/components/states";
import type { Project } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useLogSearch } from "@/lib/use-log-search";

function LogsView() {
  const { id } = useParams<{ id: string }>();
  const project = useApi<Project>(`/projects/${id}`);
  const search = useLogSearch();
  // Searching again with the same filters asks for newer records.
  const [run, setRun] = useState(0);
  const name = project.data?.name ?? "Project";

  return (
    <Page
      crumbs={[{ label: "Projects", href: "/projects" }, { label: name, href: `/projects/${id}` }, { label: "Logs" }]}
      description="The log records this project has stored, newest first. Records kept only in Loki, Elastic or Azure Monitor are not searched."
    >
      <div className="space-y-4">
        {/* Keyed by the URL's filters, so Back and shared links refill the form. */}
        <LogFilters key={search.key} projectId={id} search={search} onRepeat={() => setRun((n) => n + 1)} />
        <LogResults key={`${id}?${search.key}#${run}`} projectId={id} search={search} />
      </div>
    </Page>
  );
}

export default function ProjectLogsPage() {
  // useSearchParams needs a Suspense boundary for the static shell.
  return <Suspense fallback={<LoadingBlock />}><LogsView /></Suspense>;
}
