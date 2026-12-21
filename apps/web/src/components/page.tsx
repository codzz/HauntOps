import Link from "next/link";
import { cn } from "@/lib/utils";

export interface Crumb {
  label: string;
  href?: string;
}

/** The horizontal frame shared by every page: it spans the content area, so the top bar's rule reaches the edge. */
const container = "w-full px-4 md:px-8";
/** How wide a page's content may grow, on any screen. */
const frame = "max-w-[96rem]";

/** The trail in the top bar: the workspace first, then the path to the current page. */
function Trail({ crumbs }: { crumbs: Crumb[] }) {
  const all: Crumb[] = [{ label: "HauntOps", href: "/" }, ...crumbs];
  return (
    <nav aria-label="Breadcrumb" className="min-w-0">
      <ol className="flex min-w-0 items-center gap-x-1.5 text-sm text-muted-foreground">
        {all.map((c, i) => {
          const last = i === all.length - 1;
          return (
            <li
              key={`${c.label}-${i}`}
              className={cn(
                "flex min-w-0 items-center gap-1.5",
                // Short section names never truncate; long names (a project, an incident) give way first, the page last.
                c.label.length <= 16 ? "shrink-0" : last ? "shrink" : "max-w-56 shrink-[4]",
                !last && i > 0 && "hidden sm:flex",
              )}
            >
              {c.href && !last ? (
                <Link href={c.href} className="truncate rounded-sm py-0.5 outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring">
                  {c.label}
                </Link>
              ) : (
                <span aria-current={last ? "page" : undefined} className="max-w-[48ch] truncate py-0.5 font-medium text-foreground">{c.label}</span>
              )}
              {!last && <span aria-hidden className="text-input">/</span>}
            </li>
          );
        })}
      </ol>
    </nav>
  );
}

/**
 * The page header: a sticky top bar with the trail and the page's actions, then the title large. The last crumb is the
 * page's h1 unless the page renders its own title in the body (detail pages).
 */
export function PageHeader({ crumbs, actions, extra, description, titleInBody = false }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  /** Shown right after the title, for example a count or a DEMO DATA label. */
  extra?: React.ReactNode;
  /** One line under the title saying what the page is for. */
  description?: React.ReactNode;
  titleInBody?: boolean;
}) {
  const current = crumbs[crumbs.length - 1];
  return (
    <>
      <div className="sticky top-0 z-20 -mx-4 border-b bg-background px-4 md:-mx-8 md:px-8">
        <div className={cn("flex min-h-14 flex-wrap items-center justify-between gap-x-6 gap-y-2 py-2.5", frame)}>
          <Trail crumbs={crumbs} />
          {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
        </div>
      </div>
      {!titleInBody && current && (
        <header className={cn("space-y-1 pt-7", frame)}>
          <div className="flex min-w-0 flex-wrap items-baseline gap-3">
            <h1 className={titleClass}>{current.label}</h1>
            {extra}
          </div>
          {description && <p className="max-w-[72ch] text-[15px] leading-6 text-muted-foreground">{description}</p>}
        </header>
      )}
    </>
  );
}

/** Page titles: board-title size, bold, so each page opens like a document. */
export const titleClass = "min-w-0 text-[28px] leading-9 font-bold tracking-[-0.015em] text-balance break-words";

/** The total shown beside a list page's title. */
export function CountPill({ children }: { children: React.ReactNode }) {
  return <span className="figures rounded-md bg-muted px-1.5 py-0.5 text-[13px] text-muted-foreground">{children}</span>;
}

const widths = {
  /** Lists and dashboards. */
  wide: frame,
  /** Reading and settings pages. */
  default: "max-w-5xl",
  /** Forms. */
  narrow: "max-w-2xl",
} as const;

/** Top bar, title and a width-capped body. Every screen inside the app shell renders exactly one of these. */
export function Page({ crumbs, actions, extra, description, titleInBody, width = "wide", children }: {
  crumbs: Crumb[];
  actions?: React.ReactNode;
  extra?: React.ReactNode;
  description?: React.ReactNode;
  titleInBody?: boolean;
  width?: keyof typeof widths;
  children: React.ReactNode;
}) {
  return (
    <div className={cn(container, "pb-16")}>
      <PageHeader crumbs={crumbs} actions={actions} extra={extra} description={description} titleInBody={titleInBody} />
      {/* Every page starts on the same left edge; narrow pages are narrower, never indented. */}
      <div className={cn("w-full min-w-0 pt-6", titleInBody && "pt-7", widths[width])}>{children}</div>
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
          <h2 className="text-lg leading-7 font-bold tracking-[-0.01em]">{title}</h2>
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

/** Label and value rows in a ruled table, like a settings page's details block. */
export function DetailTable({ rows, className }: { rows: { label: string; value: React.ReactNode }[]; className?: string }) {
  return (
    <dl className={cn("divide-y", className)}>
      {rows.map((r) => (
        <div key={r.label} className="grid grid-cols-[6.5rem_minmax(0,1fr)] gap-3 px-5 py-2.5">
          <dt className="font-medium">{r.label}</dt>
          <dd className="min-w-0 break-words text-muted-foreground">{r.value}</dd>
        </div>
      ))}
    </dl>
  );
}

/**
 * A row of jump links to the sections of a long page, under the title. Links, not tabs: every section stays on the
 * page, so search in the browser and scrolling keep working.
 */
export function SectionBar({ sections }: { sections: { id: string; label: string }[] }) {
  return (
    <nav aria-label="On this page" className="-mx-1 overflow-x-auto overflow-y-hidden border-b [scrollbar-width:none] [&::-webkit-scrollbar]:hidden">
      <ul className="flex gap-1 px-1">
        {sections.map((s) => (
          <li key={s.id}>
            <a
              href={`#${s.id}`}
              className="-mb-px flex h-10 items-center border-b-2 border-transparent px-2.5 text-sm font-medium whitespace-nowrap text-muted-foreground outline-none hover:border-input hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring/50"
            >
              {s.label}
            </a>
          </li>
        ))}
      </ul>
    </nav>
  );
}
