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

/** The GitHub mark, drawn inline in the text colour so it needs no request. Decorative: the link around it has the name. */
export function GitHubMark({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 16 16" fill="currentColor" aria-hidden className={cn("size-4 shrink-0", className)}>
      <path d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27s1.36.09 2 .27c1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.01 8.01 0 0 0 16 8c0-4.42-3.58-8-8-8Z" />
    </svg>
  );
}
