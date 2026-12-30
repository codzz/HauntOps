import { Bug, Star } from "lucide-react";
import { GitHubMark } from "@/components/brand";
import { buttonVariants } from "@/components/ui/button";
import { EXTERNAL_LINK, ISSUES_URL, REPOSITORY_URL } from "@/lib/links";
import { cn } from "@/lib/utils";

/** The quiet last row of the overview: where to report a bug, and a link to star the project. */
export function FeedbackNote() {
  return (
    <section
      aria-label="Feedback"
      className="flex flex-wrap items-center justify-between gap-x-6 gap-y-3 rounded-card border bg-card px-5 py-4 print:hidden"
    >
      <div className="flex min-w-0 items-start gap-3">
        <GitHubMark className="mt-0.5 size-5 text-muted-foreground" />
        <div className="min-w-0">
          <p className="font-semibold">Found a bug? Tell us and we&apos;ll look into it.</p>
          <p className="mt-0.5 text-[13px] text-muted-foreground">Issues are public: leave out secrets and customer data.</p>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        {/* cn: the variant's border colour has to replace the base's transparent one, as in Button. */}
        <a href={ISSUES_URL} {...EXTERNAL_LINK} data-slot="button" className={cn(buttonVariants({ variant: "outline" }))}>
          <Bug aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Report a bug
        </a>
        <a href={REPOSITORY_URL} {...EXTERNAL_LINK} data-slot="button" className={buttonVariants({ variant: "ghost" })}>
          <Star aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Star on GitHub
        </a>
      </div>
    </section>
  );
}
