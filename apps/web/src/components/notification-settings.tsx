"use client";

import { useState } from "react";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import { Label } from "@/components/ui/label";
import { ApiError, api } from "@/lib/api";
import type { AccountNotificationSettings, ProjectNotificationSettings } from "@/lib/types";
import { useApi } from "@/lib/use-api";

interface ToggleProps {
  id: string;
  label: string;
  checked: boolean;
  disabled: boolean;
  onChange: (on: boolean) => Promise<void>;
}

function Toggle({ id, label, checked, disabled, onChange }: ToggleProps) {
  const [busy, setBusy] = useState(false);
  return (
    <div className="flex items-center gap-2">
      <Checkbox id={id} checked={checked} disabled={disabled || busy}
                onCheckedChange={async (v) => { setBusy(true); try { await onChange(v === true); } finally { setBusy(false); } }} />
      <Label htmlFor={id} className="font-normal">{label}</Label>
    </div>
  );
}

/** The signed-in user's own notification choices. In-app notifications are always on. */
export function AccountNotificationsCard() {
  const [version, setVersion] = useState(0);
  const settings = useApi<AccountNotificationSettings>("/account/notifications", version);
  const [error, setError] = useState<string | null>(null);
  const s = settings.data;

  async function save(email: boolean) {
    setError(null);
    try {
      await api("/account/notifications", { method: "PUT", body: JSON.stringify({ email }) });
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setVersion((v) => v + 1);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Notifications</CardTitle>
        <CardDescription>
          The bell at the top shows when an investigation you started or are assigned to finishes, and when an approval waits for you.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-2 text-sm">
        {settings.loading && !s && <LoadingBlock rows={1} />}
        {settings.error && <ErrorBlock message={settings.error} onRetry={settings.reload} />}
        {s && (
          <>
            <Toggle id="notify-email" label="Also send them to me by email" checked={s.email} disabled={!s.emailAvailable && !s.email} onChange={save} />
            {!s.emailAvailable && <p className="text-xs text-muted-foreground">Email is not set up on this installation.</p>}
          </>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}

/** A project's Slack switch. Owners change it; members see it. Uses the project's Slack integration. */
export function ProjectNotificationsCard({ projectId, isOwner }: { projectId: string; isOwner: boolean }) {
  const [version, setVersion] = useState(0);
  const settings = useApi<ProjectNotificationSettings>(`/projects/${projectId}/notifications`, version);
  const [error, setError] = useState<string | null>(null);
  const s = settings.data;

  async function save(slack: boolean) {
    setError(null);
    try {
      await api(`/projects/${projectId}/notifications`, { method: "PUT", body: JSON.stringify({ slack }) });
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Something went wrong.");
    } finally {
      setVersion((v) => v + 1);
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Slack notifications</CardTitle>
        <CardDescription>
          Posts the incident title, the project and a link to the project&apos;s Slack channel when an investigation finishes or fails. Never logs or findings.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-2 text-sm">
        {settings.loading && !s && <LoadingBlock rows={1} />}
        {settings.error && <ErrorBlock message={settings.error} onRetry={settings.reload} />}
        {s && (
          <>
            <Toggle id="notify-slack" label="Post finished investigations to Slack" checked={s.slack}
                    disabled={!isOwner || (!s.slackAvailable && !s.slack)} onChange={save} />
            {!s.slackAvailable && <p className="text-xs text-muted-foreground">Connect Slack in the project&apos;s integrations first.</p>}
            {!isOwner && <p className="text-xs text-muted-foreground">Project owners change this.</p>}
          </>
        )}
        {error && <Alert variant="destructive" role="alert"><AlertDescription>{error}</AlertDescription></Alert>}
      </CardContent>
    </Card>
  );
}
