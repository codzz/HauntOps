import Link from "next/link";
import { CircleAlert, Inbox, RotateCcw, type LucideIcon } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";

/** Placeholder rows shaped like the list that is loading. */
export function LoadingBlock({ rows = 3, rowClassName = "h-12 w-full rounded-md" }: {
  rows?: number;
  /** Size of each placeholder row; tables pass their row height, for example `h-10 rounded-sm`. */
  rowClassName?: string;
}) {
  return (
    <div role="status" aria-label="Loading" className="space-y-2">
      {Array.from({ length: rows }).map((_, i) => (
        // In dark mode bg-muted is almost the card colour, so rows inside a table panel would not show.
        <Skeleton key={i} className={`dark:bg-accent ${rowClassName}`} />
      ))}
    </div>
  );
}

export function ErrorBlock({ message, onRetry }: { message: string; onRetry?: () => void }) {
  return (
    <Alert variant="destructive" role="alert">
      <CircleAlert aria-hidden />
      <AlertTitle>Could not load this data</AlertTitle>
      <AlertDescription>
        <p>{message}</p>
        {onRetry && (
          <Button variant="outline" size="sm" className="mt-2" onClick={onRetry}>
            <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
            Try again
          </Button>
        )}
      </AlertDescription>
    </Alert>
  );
}

/** An empty state: what is missing, how to fill it, and at most one action. */
export function EmptyBlock({
  title,
  description,
  actionHref,
  actionLabel,
  actionIcon: ActionIcon,
}: {
  title: string;
  description: string;
  actionHref?: string;
  actionLabel?: string;
  /** Icon before the action label, by the button icon rule. Without it the link is text only. */
  actionIcon?: LucideIcon;
}) {
  return (
    <div className="flex flex-col items-center rounded-lg border border-dashed px-6 py-10 text-center">
      <span aria-hidden className="mb-3 grid size-10 place-items-center rounded-lg border bg-secondary">
        <Inbox className="size-5 text-muted-foreground" strokeWidth={1.75} />
      </span>
      <p className="text-sm font-semibold">{title}</p>
      <p className="mt-1 max-w-md text-muted-foreground">{description}</p>
      {actionHref && actionLabel && (
        <Link href={actionHref} data-slot="button" className={buttonVariants({ className: "mt-4 px-3" })}>
          {ActionIcon && <ActionIcon aria-hidden data-icon="inline-start" strokeWidth={1.75} />}
          {actionLabel}
        </Link>
      )}
    </div>
  );
}

/** Says that a capped list shows only part of the stored rows. Renders nothing when everything is shown. */
export function CappedNote({ shown, total, noun }: { shown: number; total: number; noun: string }) {
  if (total <= shown) return null;
  return (
    <p role="note" className="text-xs text-muted-foreground">
      Showing the first {shown.toLocaleString()} of {total.toLocaleString()} {noun}.
    </p>
  );
}
