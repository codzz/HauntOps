"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { Project } from "@/lib/types";

export default function NewProjectPage() {
  const router = useRouter();
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [repositoryUrl, setRepositoryUrl] = useState("");
  const [defaultBranch, setDefaultBranch] = useState("main");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const project = await api<Project>("/projects", {
        method: "POST",
        body: JSON.stringify({ name, description, repositoryUrl, defaultBranch }),
      });
      router.push(`/projects/${project.id}`);
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not create the project."));
    } finally {
      setBusy(false);
    }
  }

  const field = (key: string) => fieldError(error, key);

  return (
    <div className="max-w-xl space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Create project</h1>
      <p className="text-sm text-muted-foreground">
        Repository connection is optional for now. HauntOps will request read-only access only, and only when you connect one.
      </p>
      <form className="space-y-4" onSubmit={submit} noValidate>
        <div className="space-y-2">
          <Label htmlFor="name">Name</Label>
          <Input id="name" required value={name} onChange={(e) => setName(e.target.value)} aria-invalid={!!field("name")} />
          {field("name") && <p className="text-sm text-destructive">{field("name")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="description">Description</Label>
          <Textarea id="description" value={description} onChange={(e) => setDescription(e.target.value)} />
          {field("description") && <p className="text-sm text-destructive">{field("description")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="repositoryUrl">Repository URL (optional)</Label>
          <Input id="repositoryUrl" value={repositoryUrl} onChange={(e) => setRepositoryUrl(e.target.value)} placeholder="https://" />
          {field("repositoryUrl") && <p className="text-sm text-destructive">{field("repositoryUrl")}</p>}
        </div>
        <div className="space-y-2">
          <Label htmlFor="defaultBranch">Default branch</Label>
          <Input id="defaultBranch" value={defaultBranch} onChange={(e) => setDefaultBranch(e.target.value)} />
        </div>
        {error && Object.keys(error.fieldErrors).length === 0 && (
          <Alert variant="destructive" role="alert">
            <AlertDescription>{error.message}</AlertDescription>
          </Alert>
        )}
        <Button type="submit" disabled={busy}>
          {busy ? "Creating…" : "Create project"}
        </Button>
      </form>
    </div>
  );
}
