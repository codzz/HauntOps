import Link from "next/link";
import { CircleAlert, Inbox } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";

/** Placeholder rows shaped like the list that is loading. */
export function LoadingBlock({ rows = 3 }: { rows?: number }) {
  return (
    <div role="status" aria-label="Loading" className="space-y-2">
      {Array.from({ length: rows }).map((_, i) => (
        <Skeleton key={i} className="h-12 w-full rounded-md" />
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
}: {
  title: string;
  description: string;
  actionHref?: string;
  actionLabel?: string;
}) {
  return (
    <div className="flex flex-col items-center rounded-lg border border-dashed px-6 py-10 text-center">
      <span aria-hidden className="mb-3 grid size-10 place-items-center rounded-lg border bg-secondary">
        <Inbox className="size-5 text-muted-foreground" strokeWidth={1.75} />
      </span>
      <p className="text-sm font-semibold">{title}</p>
      <p className="mt-1 max-w-md text-muted-foreground">{description}</p>
      {actionHref && actionLabel && (
        <Link href={actionHref} className={buttonVariants({ className: "mt-4 px-3" })}>
          {actionLabel}
        </Link>
      )}
    </div>
  );
}
