import { Download } from "lucide-react";
import { buttonVariants } from "@/components/ui/button";

interface Props {
  /** What is exported, for the links' accessible names ("incidents", "audit trail"). */
  what: string;
  /** The download address for a format; the API answers with an attachment. */
  href: (format: "csv" | "json") => string;
}

/** CSV and JSON download links. Plain links: the session cookie goes with them and the browser saves the file. */
export function ExportLinks({ what, href }: Props) {
  return (
    <span className="inline-flex items-center gap-1">
      {(["csv", "json"] as const).map((format) => (
        <a key={format} href={href(format)} download data-slot="button" aria-label={`Export ${what} as ${format.toUpperCase()}`}
           className={buttonVariants({ variant: "outline", size: "sm" })}>
          <Download aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          {format.toUpperCase()}
        </a>
      ))}
    </span>
  );
}
