"use client";

import type { SelfHostedServer } from "@/lib/repository-hosts";

const OPTIONS: { value: SelfHostedServer; label: string }[] = [
  { value: "GitLab", label: "Self-hosted GitLab" },
  { value: "GitHubEnterprise", label: "GitHub Enterprise Server" },
  { value: "", label: "Something else (saved, not read)" },
];

/** For a repository on a server other than github.com, gitlab.com or Azure DevOps: which software that server runs. */
export function ServerChoice({ value, onChange, name }: { value: SelfHostedServer; onChange: (v: SelfHostedServer) => void; name: string }) {
  return (
    <div role="radiogroup" aria-label="Which server is this?" className="space-y-2 rounded-md border p-3 text-sm">
      <p className="font-medium">Which server is this?</p>
      {OPTIONS.map((o) => (
        <label key={o.value || "other"} className="flex items-center gap-2">
          <input type="radio" name={name} value={o.value} checked={value === o.value} onChange={() => onChange(o.value)}
                 className="size-4 accent-primary" />
          {o.label}
        </label>
      ))}
      <p className="text-xs text-muted-foreground">
        The server must use HTTPS. A server on a private network is only reached when the installation sets
        HAUNTOPS_ALLOW_PRIVATE_HOSTS=true.
      </p>
    </div>
  );
}
