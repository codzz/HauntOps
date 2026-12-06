import Link from "next/link";
import { House } from "lucide-react";
import { AuthLayout } from "@/components/auth-layout";
import { buttonVariants } from "@/components/ui/button";

/** Unknown URLs: a page in the product's own style with a way back, instead of the framework's default 404. */
export default function NotFound() {
  return (
    <AuthLayout title="Page not found" subtitle="This address does not lead anywhere in HauntOps.">
      <p className="text-muted-foreground">
        The link may be old, or the project, incident or approval it pointed to was deleted or is not shared with you.
      </p>
      <Link href="/" data-slot="button" className={buttonVariants()}>
        <House aria-hidden data-icon="inline-start" strokeWidth={1.75} />
        Go to the overview
      </Link>
    </AuthLayout>
  );
}
