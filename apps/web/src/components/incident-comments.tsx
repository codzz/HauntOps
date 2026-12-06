"use client";

import { useState } from "react";
import { MessageSquarePlus, Trash2 } from "lucide-react";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, api, fieldError } from "@/lib/api";
import type { IncidentComment } from "@/lib/types";
import { useApi } from "@/lib/use-api";

/** Notes from the team on one incident, oldest first. Plain text; comments are never sent to the model. */
export function IncidentComments({ incidentId }: { incidentId: string }) {
  const comments = useApi<IncidentComment[]>(`/incidents/${incidentId}/comments`);
  const [body, setBody] = useState("");
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  async function add(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/incidents/${incidentId}/comments`, { method: "POST", body: JSON.stringify({ body }) });
      setBody("");
      comments.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not add the comment."));
    } finally {
      setBusy(false);
    }
  }

  async function remove(id: string) {
    setError(null);
    try {
      await api(`/incidents/${incidentId}/comments/${id}`, { method: "DELETE" });
      comments.reload();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Could not delete the comment."));
    }
  }

  return (
    <Card>
      <CardHeader><CardTitle>Comments</CardTitle></CardHeader>
      <CardContent className="space-y-4 text-sm">
        {comments.loading && !comments.data && <LoadingBlock rows={1} />}
        {comments.error && <ErrorBlock message={comments.error} onRetry={comments.reload} />}
        {comments.data && comments.data.length === 0 && <p className="text-muted-foreground">No comments yet. Note what was tried, who was told, what is next.</p>}
        {comments.data && comments.data.length > 0 && (
          <ol aria-label="Comments" className="space-y-3">
            {comments.data.map((c) => (
              <li key={c.id} className="space-y-1 rounded-md border p-3">
                <p className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
                  <span className="font-medium text-foreground">{c.authorName ?? "Deleted user"}</span>
                  <time dateTime={c.createdAt}>{new Date(c.createdAt).toLocaleString()}</time>
                  {c.canDelete && (
                    <Button variant="ghost" size="xs" className="ml-auto" aria-label={`Delete comment from ${new Date(c.createdAt).toLocaleString()}`}
                            onClick={() => void remove(c.id)}>
                      <Trash2 aria-hidden strokeWidth={1.75} />
                    </Button>
                  )}
                </p>
                <p className="leading-6 whitespace-pre-wrap">{c.body}</p>
              </li>
            ))}
          </ol>
        )}
        <form className="space-y-2" onSubmit={add} noValidate>
          <Label htmlFor={`comment-${incidentId}`}>Add a comment</Label>
          <Textarea id={`comment-${incidentId}`} rows={3} value={body} onChange={(e) => setBody(e.target.value)} aria-invalid={!!fieldError(error, "body")} />
          {error && <Alert variant="destructive" role="alert"><AlertDescription>{fieldError(error, "body") ?? error.message}</AlertDescription></Alert>}
          <Button type="submit" variant="outline" disabled={busy || !body.trim()}>
            <MessageSquarePlus aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            {busy ? "Adding…" : "Add comment"}
          </Button>
        </form>
      </CardContent>
    </Card>
  );
}
