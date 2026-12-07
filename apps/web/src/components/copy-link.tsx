"use client";

import { useState } from "react";
import { Check, Copy } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

/** A link to pass on privately, with a copy button. */
export function CopyLink({ label, link }: { label: string; link: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="flex max-w-xl items-center gap-2">
      <Input aria-label={label} readOnly value={link} className="font-mono text-xs" onFocus={(e) => e.currentTarget.select()} />
      <Button type="button" variant="outline" onClick={() => {
        void navigator.clipboard?.writeText(link).then(() => setCopied(true));
      }}>
        {copied ? <Check aria-hidden data-icon="inline-start" strokeWidth={1.75} /> : <Copy aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
        {copied ? "Copied" : "Copy"}
      </Button>
    </div>
  );
}
