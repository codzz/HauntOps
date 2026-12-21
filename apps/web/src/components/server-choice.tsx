"use client";

import { RadioCard, RadioGroup } from "@/components/ui/radio-group";
import type { SelfHostedServer } from "@/lib/repository-hosts";

const OPTIONS: { value: SelfHostedServer; label: string; description: string }[] = [
  { value: "GitLab", label: "Self-hosted GitLab", description: "Read through the GitLab API." },
  { value: "GitHubEnterprise", label: "GitHub Enterprise Server", description: "Read through the GitHub API on your server." },
  { value: "", label: "Something else", description: "The address is saved but the repository is not read." },
];

interface ServerChoiceProps {
  value: SelfHostedServer;
  onChange: (v: SelfHostedServer) => void;
  name: string;
}

/** For a repository on a server other than github.com, gitlab.com or Azure DevOps: which software that server runs. */
export function ServerChoice({ value, onChange, name }: ServerChoiceProps) {
  const labelId = `${name}-label`;
  return (
    <div className="space-y-2.5">
      <p id={labelId} className="text-sm font-medium">Which server is this?</p>
      <RadioGroup name={name} aria-labelledby={labelId} value={value} onValueChange={(v) => onChange(v as SelfHostedServer)}>
        {OPTIONS.map((o) => (
          <RadioCard key={o.value || "other"} value={o.value} label={o.label} description={o.description} />
        ))}
      </RadioGroup>
      <p className="text-xs text-muted-foreground">
        The server must use HTTPS. A server on a private network is only reached when the installation sets{" "}
        <code className="font-mono text-[11px]">HAUNTOPS_ALLOW_PRIVATE_HOSTS=true</code>.
      </p>
    </div>
  );
}
