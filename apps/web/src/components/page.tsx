import Link from "next/link";
import { ChevronRight } from "lucide-react";
import { cn } from "@/lib/utils";

export interface Crumb {
  label: string;
  href?: string;
}

/** The horizontal frame shared by every page. */
const container = "w-full max-w-[88rem] px-4 md:px-6";

/**
 * The single page header: the trail above, the title large, the page's actions on the right. The last crumb is the
 * page's h1 unless the page renders its own title in the body (detail pages).
 */
export function PageHeader({ crumbs, actions, extra, titleInBody = false }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  /** Shown right after the title, for example a count or a DEMO DATA label. */
  extra?: React.ReactNode;
  titleInBody?: boolean;
}) {
  const current = crumbs[crumbs.length - 1];
  // A single-section page needs no trail: its title already says where you are.
  const trail = titleInBody ? crumbs : crumbs.slice(0, -1);
  return (
    <header className={cn("flex flex-wrap justify-between gap-x-6 gap-y-3", trail.length > 0 ? "items-end" : "items-center")}>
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

/** Page titles: working size, so the content under them leads. */
export const titleClass = "min-w-0 text-[1.375rem] leading-7 font-semibold tracking-[-0.012em] text-balance break-words";

/** The total shown beside a list page's title. */
export function CountPill({ children }: { children: React.ReactNode }) {
  return <span className="text-[15px] text-muted-foreground tabular-nums">{children}</span>;
}

const widths = {
  /** Lists and dashboards. */
  wide: "",
  /** Reading and settings pages. */
  default: "max-w-4xl",
  /** Forms. */
  narrow: "max-w-2xl",
} as const;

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
    <div className={cn(container, "pt-5 pb-12")}>
      {/* Every page starts on the same left edge; narrow pages are narrower, never indented. */}
      <div className={cn("w-full space-y-5", widths[width])}>
        <PageHeader crumbs={crumbs} actions={actions} extra={extra} titleInBody={titleInBody} />
        <div className="min-w-0">{children}</div>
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
