import Link from "next/link";
import { ChevronRight } from "lucide-react";
import { cn } from "@/lib/utils";

export interface Crumb {
  label: string;
  href?: string;
  icon?: React.ComponentType<{ className?: string; strokeWidth?: number; "aria-hidden"?: boolean }>;
}

/**
 * The single page header: breadcrumb on the left, the page's actions on the right, 48px high and pinned while the
 * content scrolls. The last crumb is the page's h1 unless the page renders its own title in the body (detail pages).
 */
export function PageHeader({ crumbs, actions, extra, titleInBody = false }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  /** Shown right after the last crumb, for example a DEMO DATA label. */
  extra?: React.ReactNode;
  titleInBody?: boolean;
}) {
  return (
    <header className="sticky top-0 z-10 flex min-h-12 shrink-0 flex-wrap items-center justify-between gap-x-4 gap-y-2 border-b bg-background/95 px-5 py-2 backdrop-blur supports-[backdrop-filter]:bg-background/80">
      <nav aria-label="Breadcrumb" className="min-w-0">
        <ol className="flex min-w-0 items-center gap-1.5 text-sm">
          {crumbs.map((c, i) => {
            const last = i === crumbs.length - 1;
            const Icon = c.icon;
            const content = (
              <>
                {Icon && <Icon aria-hidden className="size-4 shrink-0 text-muted-foreground" strokeWidth={1.75} />}
                <span className="truncate">{c.label}</span>
              </>
            );
            return (
              <li key={`${c.label}-${i}`} className={cn("flex min-w-0 items-center gap-1.5", !last && "shrink-0")}>
                {c.href && !last ? (
                  <Link href={c.href} className="flex min-w-0 items-center gap-1.5 rounded-md px-1 text-muted-foreground outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring/50">
                    {content}
                  </Link>
                ) : last && !titleInBody ? (
                  <h1 className="flex min-w-0 items-center gap-1.5 px-1 font-medium">{content}</h1>
                ) : (
                  <span aria-current={last ? "page" : undefined} className="flex min-w-0 items-center gap-1.5 px-1 font-medium">{content}</span>
                )}
                {!last && <ChevronRight aria-hidden className="size-3.5 shrink-0 text-muted-foreground/70" />}
              </li>
            );
          })}
          {extra && <li className="flex shrink-0 items-center">{extra}</li>}
        </ol>
      </nav>
      {actions && <div className="flex shrink-0 flex-wrap items-center gap-2">{actions}</div>}
    </header>
  );
}

const widths = {
  /** Lists and dashboards. */
  wide: "max-w-6xl",
  /** Reading and settings pages. */
  default: "max-w-4xl",
  /** Forms. */
  narrow: "max-w-2xl",
} as const;

/** Header plus a padded, width-capped body. Every screen inside the app shell renders exactly one of these. */
export function Page({ crumbs, actions, extra, titleInBody, width = "wide", children }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  extra?: React.ReactNode;
  titleInBody?: boolean;
  width?: keyof typeof widths;
  children: React.ReactNode;
}) {
  return (
    <>
      <PageHeader crumbs={crumbs} actions={actions} extra={extra} titleInBody={titleInBody} />
      <div className={cn("mx-auto w-full px-5 py-6 md:px-8 md:py-8", widths[width])}>{children}</div>
    </>
  );
}

/** A titled block inside a page: 14px semibold heading, optional description and control, then content. */
export function Section({ title, description, action, children, className, ...rest }: {
  title: string;
  description?: React.ReactNode;
  action?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
} & Omit<React.ComponentProps<"section">, "title">) {
  return (
    <section className={cn("space-y-3", className)} {...rest}>
      <div className="flex min-h-7 flex-wrap items-end justify-between gap-3">
        <div className="space-y-0.5">
          <h2 className="text-sm font-semibold">{title}</h2>
          {description && <p className="max-w-[65ch] text-muted-foreground">{description}</p>}
        </div>
        {action}
      </div>
      {children}
    </section>
  );
}

/** Label and value pairs in two aligned columns, instead of "Label: value" sentences. */
export function Facts({ items, className }: { items: { label: string; value: React.ReactNode }[]; className?: string }) {
  return (
    <dl className={cn("grid grid-cols-[minmax(7rem,max-content)_1fr] gap-x-6 gap-y-2", className)}>
      {items.map((i) => (
        <div key={i.label} className="contents">
          <dt className="text-muted-foreground">{i.label}</dt>
          <dd className="min-w-0 break-words">{i.value}</dd>
        </div>
      ))}
    </dl>
  );
}
