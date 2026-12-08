import Link from "next/link";
import { ChevronRight } from "lucide-react";
import { cn } from "@/lib/utils";

export interface Crumb {
  label: string;
  href?: string;
}

/** The horizontal frame shared by every page. */
const container = "mx-auto w-full max-w-[88rem] px-4 md:px-8";

/**
 * The single page header: the trail above, the title large, the page's actions on the right. The last crumb is the
 * page's h1 unless the page renders its own title in the body (detail pages).
 */
export function PageHeader({ crumbs, actions, extra, titleInBody = false, className }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  /** Shown right after the title, for example a count or a DEMO DATA label. */
  extra?: React.ReactNode;
  titleInBody?: boolean;
  className?: string;
}) {
  const current = crumbs[crumbs.length - 1];
  // A single-section page needs no trail: its title already says where you are.
  const trail = titleInBody ? crumbs : crumbs.slice(0, -1);
  return (
    <header className={cn("flex flex-wrap items-end justify-between gap-x-6 gap-y-3", className)}>
      <div className="min-w-0 space-y-1">
        {trail.length > 0 && (
          <nav aria-label="Breadcrumb">
            <ol className="flex min-w-0 flex-wrap items-center gap-x-1 text-[13px] text-muted-foreground">
              {trail.map((c, i) => (
                <li key={`${c.label}-${i}`} className="flex min-w-0 items-center gap-1">
                  {c.href && i < crumbs.length - 1 ? (
                    <Link href={c.href} className="truncate rounded-md py-0.5 underline-offset-4 outline-none hover:text-foreground hover:underline focus-visible:ring-2 focus-visible:ring-ring">
                      {c.label}
                    </Link>
                  ) : (
                    <span aria-current={i === crumbs.length - 1 ? "page" : undefined} className="max-w-[40ch] truncate py-0.5 text-foreground">{c.label}</span>
                  )}
                  {i < trail.length - 1 && <ChevronRight aria-hidden className="size-3.5 shrink-0" />}
                </li>
              ))}
            </ol>
          </nav>
        )}
        {!titleInBody && current && (
          <div className="flex min-w-0 flex-wrap items-center gap-3">
            <h1 className={titleClass}>{current.label}</h1>
            {extra}
          </div>
        )}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </header>
  );
}

/** Page titles: large, medium weight and tight, so size does the work instead of boldness. */
export const titleClass = "min-w-0 text-[1.75rem] leading-9 font-medium tracking-[-0.022em] text-balance break-words md:text-[2rem] md:leading-10";

/** The total shown beside a list page's title. */
export function CountPill({ children }: { children: React.ReactNode }) {
  return <span className="rounded-full bg-card px-2.5 py-0.5 text-[13px] font-medium text-muted-foreground tabular-nums">{children}</span>;
}

const widths = {
  /** Lists and dashboards. */
  wide: "",
  /** Reading and settings pages. */
  default: "max-w-4xl",
  /** Forms. */
  narrow: "max-w-2xl",
} as const;

/**
 * Reading pages and forms are asymmetric on large screens: the title holds a column of its own on the left and stays in
 * view, the content takes the measure it needs beside it.
 */
const split = "xl:grid xl:grid-cols-[14rem_minmax(0,1fr)] 2xl:grid-cols-[18rem_minmax(0,1fr)] xl:items-start xl:gap-8 xl:space-y-0";
const rail = "xl:sticky xl:top-8 xl:flex-col xl:items-start xl:justify-start";

/** Header plus a width-capped body. Every screen inside the app shell renders exactly one of these. */
export function Page({ crumbs, actions, extra, titleInBody, width = "wide", children }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  extra?: React.ReactNode;
  titleInBody?: boolean;
  width?: keyof typeof widths;
  children: React.ReactNode;
}) {
  return (
    <div className={cn(container, "pt-6 pb-12 md:pt-8")}>
      <div className={cn("space-y-6", width !== "wide" && split)}>
        <PageHeader crumbs={crumbs} actions={actions} extra={extra} titleInBody={titleInBody} className={width === "wide" ? undefined : rail} />
        <div className={cn("min-w-0", widths[width])}>{children}</div>
      </div>
    </div>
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
          <h2 className="text-[15px] font-semibold tracking-[-0.006em]">{title}</h2>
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
