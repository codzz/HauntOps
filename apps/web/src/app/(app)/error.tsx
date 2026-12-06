"use client";

import Link from "next/link";
import { House, RotateCcw } from "lucide-react";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button, buttonVariants } from "@/components/ui/button";

/**
 * A page that failed while rendering. The app frame (navigation, search, account) stays usable, so the user can retry
 * or go elsewhere. Production builds only show a reference code, never the error text from the server.
 */
export default function AppError({ error, retry }: { error: unknown; retry: () => void }) {
  const digest = error instanceof Error && "digest" in error && typeof error.digest === "string" ? error.digest : null;
  return (
    <div className="mx-auto w-full max-w-xl space-y-4 px-6 py-12">
      <Alert variant="destructive" role="alert">
        <AlertTitle>This page could not be shown</AlertTitle>
        <AlertDescription>
          Something went wrong while showing it. Trying again often helps; nothing you saved is lost.
          {digest && <span className="mt-1 block text-xs">Reference: <code>{digest}</code></span>}
        </AlertDescription>
      </Alert>
      <div className="flex flex-wrap gap-2">
        <Button onClick={() => retry()}>
          <RotateCcw aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Try again
        </Button>
        <Link href="/" data-slot="button" className={buttonVariants({ variant: "outline" })}>
          <House aria-hidden data-icon="inline-start" strokeWidth={1.75} />
          Go to the overview
        </Link>
      </div>
    </div>
  );
}
