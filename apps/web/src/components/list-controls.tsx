"use client";

import { ArrowDown, ArrowLeft, ArrowUp, ChevronsUpDown } from "lucide-react";
import { EmptyBlock } from "@/components/states";
import { Button } from "@/components/ui/button";
import { Pagination, PaginationContent, PaginationItem, PaginationNext, PaginationPrevious } from "@/components/ui/pagination";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { TableHead } from "@/components/ui/table";
import type { ListParams } from "@/lib/use-list-params";
import { cn } from "@/lib/utils";

/**
 * A sortable column header. The button reads as header text; the active key shows one arrow and the label turns
 * `text-foreground`. Inactive keys reveal a muted up/down icon on hover or keyboard focus only.
 * `align="right"` is for numeric and date columns and puts the icon before the label.
 */
export function SortableHeader<K extends string>({ label, sortKey, params, align = "left", className }: {
  label: string;
  sortKey: K;
  params: Pick<ListParams<K>, "sort" | "dir" | "sortBy">;
  align?: "left" | "right";
  className?: string;
}) {
  const active = params.sort === sortKey;
  const Icon = !active ? ChevronsUpDown : params.dir === "asc" ? ArrowUp : ArrowDown;
  const icon = (
    <Icon
      aria-hidden
      strokeWidth={1.75}
      className={cn(
        "size-3.5 shrink-0",
        !active && "opacity-0 transition-opacity group-hover:opacity-100 group-focus-visible:opacity-100 motion-reduce:transition-none",
      )}
    />
  );
  return (
    <TableHead
      aria-sort={active ? (params.dir === "asc" ? "ascending" : "descending") : undefined}
      className={cn(align === "right" && "text-right", className)}
    >
      <button
        type="button"
        onClick={() => params.sortBy(sortKey)}
        className={cn(
          "group -mx-1 inline-flex h-6 items-center gap-1 rounded-sm px-1 font-medium outline-none focus-visible:ring-3 focus-visible:ring-ring/50",
          active && "text-foreground",
        )}
      >
        {align === "right" && icon}
        {label}
        {align === "left" && icon}
      </button>
    </TableHead>
  );
}

const footerStrip = "flex h-11 items-center justify-between gap-3 border-t text-xs text-muted-foreground in-data-[slot=table-panel]:px-5";

/**
 * The table panel's footer strip: "51–100 of 312" on the left; "Rows per page" and the previous and next
 * icon buttons on the right. Previous and next are links to `?page=`, disabled at the first and last page.
 */
export function ListPagination<K extends string>({ total, params, itemCount }: {
  total: number;
  params: Pick<ListParams<K>, "page" | "pageSize" | "pageSizes" | "skip" | "update" | "hrefFor">;
  /** Rows shown on this page. */
  itemCount: number;
}) {
  const first = itemCount > 0 ? params.skip + 1 : 0;
  const last = params.skip + itemCount;
  const hasPrevious = params.page > 1;
  const hasNext = last < total;
  const sizes = params.pageSizes.map((s) => ({ value: String(s), label: String(s) }));
  return (
    <div className={footerStrip}>
      <p role="status" aria-live="polite" className="tabular-nums">
        {first}–{last} of {total}
      </p>
      <div className="flex items-center gap-2">
        <span aria-hidden className="hidden sm:inline">Rows per page</span>
        <Select items={sizes} value={String(params.pageSize)} onValueChange={(v) => v && params.update({ size: v })}>
          <SelectTrigger aria-label="Rows per page" className="hidden w-auto tabular-nums sm:flex">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {sizes.map((s) => <SelectItem key={s.value} value={s.value}>{s.label}</SelectItem>)}
          </SelectContent>
        </Select>
        <Pagination>
          <PaginationContent>
            <PaginationItem>
              <PaginationPrevious href={hasPrevious ? params.hrefFor({ page: params.page - 1 }) : undefined} replace scroll={false} />
            </PaginationItem>
            <PaginationItem>
              <PaginationNext href={hasNext ? params.hrefFor({ page: params.page + 1 }) : undefined} replace scroll={false} />
            </PaginationItem>
          </PaginationContent>
        </Pagination>
      </div>
    </div>
  );
}

/**
 * The same footer strip for load-more lists: the count on the left, a text-only ghost "Load more" button on the
 * right while more exists, and `doneText` once everything is loaded.
 */
export function LoadMoreFooter({ countText, hasMore, onLoadMore, loading, doneText, label = "Load more" }: {
  countText: string;
  hasMore: boolean;
  onLoadMore: () => void;
  loading: boolean;
  doneText?: string;
  /** The button text; one of the text-only load-more family, for example "Load older events". */
  label?: string;
}) {
  return (
    <div className={footerStrip}>
      <p role="status" aria-live="polite" className="tabular-nums">{countText}</p>
      {hasMore ? (
        <Button variant="ghost" onClick={onLoadMore} disabled={loading} aria-busy={loading || undefined}>
          {label}
        </Button>
      ) : (
        doneText && <span>{doneText}</span>
      )}
    </div>
  );
}

/** Shown when a link asks for a page past the last one. */
export function EmptyPage({ firstPageHref }: { firstPageHref: string }) {
  return (
    <EmptyBlock
      title="This page is empty"
      description="There are fewer results than this link expects."
      actionHref={firstPageHref}
      actionLabel="Go to the first page"
      actionIcon={ArrowLeft}
    />
  );
}
