import { BrandMark, BrandName } from "@/components/brand";

/**
 * Signed-out screens: the product mark top left and one centred column on the page background, with no card, as in
 * the reference sign-up page. The column is 360px so forms read as a single line of intent.
 */
export function AuthLayout({ title, subtitle, children, aside }: {
  title: string;
  subtitle: string;
  children: React.ReactNode;
  /** Shown top right, for example a link to the other auth screen. */
  aside?: React.ReactNode;
}) {
  return (
    <div className="flex min-h-dvh flex-col bg-background">
      <header className="flex h-16 items-center justify-between px-6">
        <span className="flex items-center gap-2">
          <BrandMark className="size-7" />
          <BrandName className="text-[15px]" />
        </span>
        {aside && <span className="text-muted-foreground">{aside}</span>}
      </header>
      <main className="flex flex-1 items-start justify-center px-6 pt-[12vh] pb-16">
        <div className="w-full max-w-[360px] space-y-8">
          <div className="space-y-1">
            <h1 className="text-xl leading-7 font-semibold">{title}</h1>
            <p className="text-xl leading-7 font-semibold text-muted-foreground">{subtitle}</p>
          </div>
          {children}
        </div>
      </main>
    </div>
  );
}

/** "or" between two ways to continue. */
export function OrRule() {
  return (
    <div className="flex items-center gap-3 text-xs text-muted-foreground" role="separator">
      <span className="h-px flex-1 bg-border" />
      or
      <span className="h-px flex-1 bg-border" />
    </div>
  );
}
