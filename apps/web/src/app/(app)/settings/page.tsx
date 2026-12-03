"use client";

import { OriginBadge } from "@/components/badges";
import { ErrorBlock, LoadingBlock } from "@/components/states";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { AppConfig, User } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function SettingsPage() {
  const me = useApi<User>("/auth/me");
  const config = useApi<AppConfig>("/config");

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Settings</h1>

      <Card>
        <CardHeader>
          <CardTitle>Account</CardTitle>
        </CardHeader>
        <CardContent className="space-y-1 text-sm">
          {me.loading && <LoadingBlock rows={1} />}
          {me.error && <ErrorBlock message={me.error} onRetry={me.reload} />}
          {me.data && (
            <>
              <p className="flex items-center gap-2">{me.data.displayName} <OriginBadge origin={me.data.origin} /></p>
              <p className="text-muted-foreground">{me.data.email}</p>
            </>
          )}
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>Deployment</CardTitle>
        </CardHeader>
        <CardContent className="space-y-1 text-sm">
          {config.loading && <LoadingBlock rows={1} />}
          {config.error && <ErrorBlock message={config.error} onRetry={config.reload} />}
          {config.data && (
            <>
              <p>Profile: <strong>{config.data.profile}</strong></p>
              {config.data.demoMode && (
                <p className="text-muted-foreground">
                  The demo profile seeds sample data labelled DEMO DATA. Use the standard profile for real projects.
                </p>
              )}
            </>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
