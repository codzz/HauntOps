import type { IntegrationKind, RepositoryKind } from "@/lib/types";

/** What a server other than github.com, gitlab.com and Azure DevOps runs, as the API's repositoryHost expects it. */
export type SelfHostedServer = "" | "GitLab" | "GitHubEnterprise";

export interface HostInfo {
  /** Shown to people: "GitHub", "GitLab", "Azure DevOps", "GitHub Enterprise". */
  label: string;
  /** The integration that holds this host's token. */
  integration: IntegrationKind;
  /** What kind of token to create, and with which permissions. */
  tokenHelp: string;
}

const HOSTS: Partial<Record<RepositoryKind, HostInfo>> = {
  GitHub: {
    label: "GitHub", integration: "GitHub",
    tokenHelp: "Create a fine-grained personal access token for this repository with Contents: read-only and Metadata: read-only, and nothing else.",
  },
  GitHubEnterprise: {
    label: "GitHub Enterprise", integration: "GitHub",
    tokenHelp: "Create a fine-grained personal access token on your GitHub Enterprise server with Contents: read-only and Metadata: read-only.",
  },
  GitLab: {
    label: "GitLab", integration: "GitLab",
    tokenHelp: "Create a personal, project or group access token with the read_repository scope only.",
  },
  AzureDevOps: {
    label: "Azure DevOps", integration: "AzureDevOps",
    tokenHelp: "Create a personal access token for the organization with Code (Read) only.",
  },
};

/** Host details of a repository kind HauntOps can read from a hosting service; null for none, local or unsupported. */
export function hostInfo(kind: RepositoryKind | null | undefined): HostInfo | null {
  return (kind && HOSTS[kind]) ?? null;
}

/**
 * The repository kind a URL will be stored as, judged in the browser the same way the API does: github.com, gitlab.com and
 * Azure DevOps by their address, any other server by what the person says it runs. Null when nothing is entered.
 */
export function kindOfUrl(url: string, server: SelfHostedServer): RepositoryKind | null {
  const value = url.trim();
  if (!value) return null;
  if (/^(https?:\/\/(www\.)?github\.com\/|git@github\.com:)/i.test(value)) return "GitHub";
  if (/^(https?:\/\/(www\.)?gitlab\.com\/|git@gitlab\.com:)/i.test(value)) return "GitLab";
  if (/^https?:\/\/([^/@]+@)?(dev\.azure\.com|[^/]+\.visualstudio\.com)\//i.test(value)) return "AzureDevOps";
  return server === "" ? "Unsupported" : server;
}

/** True when the URL is on a server the person must name (not github.com, gitlab.com or Azure DevOps). */
export function needsServerChoice(url: string): boolean {
  return kindOfUrl(url, "") === "Unsupported" && /^https?:\/\//i.test(url.trim());
}
