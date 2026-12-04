import Image from "next/image";
import { cn } from "@/lib/utils";

/**
 * The ghost mark from the HauntOps logo. Decorative: the name next to it is the accessible label. The dark variant has
 * a light body and the same dark lens and green code, so it reads on dark surfaces.
 */
export function BrandMark({ className }: { className?: string }) {
  return (
    <>
      <Image src="/brand/hauntops-mark.png" alt="" aria-hidden width={256} height={256} unoptimized loading="eager" className={cn("shrink-0 dark:hidden", className)} />
      <Image src="/brand/hauntops-mark-dark.png" alt="" aria-hidden width={256} height={256} unoptimized loading="eager" className={cn("hidden shrink-0 dark:block", className)} />
    </>
  );
}

/** The product name as live text: "Haunt" in the ink colour and "Ops" in the logo green. */
export function BrandName({ className }: { className?: string }) {
  return (
    <span className={cn("font-bold tracking-tight text-foreground", className)}>
      Haunt<span className="text-primary">Ops</span>
    </span>
  );
}
