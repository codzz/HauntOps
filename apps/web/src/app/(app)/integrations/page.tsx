import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";

// Static on purpose: no integration is implemented yet, so every entry says so. Nothing is shown as connected.
const categories = [
  { name: "Source control", providers: ["GitHub", "GitLab", "Azure DevOps"] },
  { name: "Logs and observability", providers: ["Generic webhook / structured logs", "Prometheus", "Grafana Loki", "Elastic", "Azure Monitor"] },
  { name: "CI/CD", providers: ["GitHub Actions", "GitLab CI", "Azure Pipelines", "Jenkins"] },
  { name: "Issue tracking", providers: ["Jira"] },
  { name: "Notifications", providers: ["Slack"] },
  { name: "AI model providers", providers: ["Recorded replay (default)", "Live hosted model"] },
];

export default function IntegrationsPage() {
  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">Integrations</h1>
      <p className="max-w-2xl text-sm text-muted-foreground">
        HauntOps works with a repository and a manually submitted incident. Integrations are optional. None are implemented
        yet, so none are listed as supported or connected.
      </p>
      <div className="grid gap-4 md:grid-cols-2">
        {categories.map((c) => (
          <Card key={c.name}>
            <CardHeader>
              <CardTitle>{c.name}</CardTitle>
            </CardHeader>
            <CardContent>
              <ul className="space-y-2 text-sm">
                {c.providers.map((p) => (
                  <li key={p} className="flex items-center justify-between gap-2">
                    <span>{p}</span>
                    <Badge variant="outline">Not available yet</Badge>
                  </li>
                ))}
              </ul>
            </CardContent>
          </Card>
        ))}
      </div>
    </div>
  );
}
