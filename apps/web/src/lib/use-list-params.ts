"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useCallback, useMemo } from "react";

export type SortDir = "asc" | "desc";

export interface ListParamsConfig<K extends string> {
  sortKeys: readonly K[];
  defaultSort: K;
  /** The direction a key starts in when the user first sorts by it. */
  defaultDir: Record<K, SortDir>;
  pageSizes?: readonly number[];
  defaultPageSize?: number;
}

/** A value of `null`, `undefined` or `""` removes the parameter. */
export type ListParamsPatch = Record<string, string | number | null | undefined>;

export interface ListParams<K extends string> {
  /** A URL parameter, or `""` when absent. */
  get(name: string): string;
  sort: K;
  dir: SortDir;
  /** 1-based. */
  page: number;
  pageSize: number;
  pageSizes: readonly number[];
  /** Rows before this page: `(page - 1) * pageSize`. */
  skip: number;
  /** True when the URL asks for a sort other than the default key and direction. */
  sorted: boolean;
  /** Replaces the URL. Removes `page` unless the patch sets it or `resetPage` is false. */
  update(patch: ListParamsPatch, options?: { resetPage?: boolean }): void;
  /** Sorts by `key`: toggles the direction when it is already the sort key, else uses the key's default. */
  sortBy(key: K): void;
  /** The href `update(patch)` would navigate to, for links. */
  hrefFor(patch: ListParamsPatch): string;
}

const DEFAULT_PAGE_SIZES = [25, 50, 100] as const;

/**
 * List state (filters, sort, direction, page and page size) kept in the URL, so reload, Back and shared links
 * restore it. Default values are left out of the URL. Pages using this hook render inside `<Suspense>`.
 * Pass a module-level `config` constant so the returned functions keep their identity between renders.
 */
export function useListParams<K extends string>(config: ListParamsConfig<K>): ListParams<K> {
  const { sortKeys, defaultSort, defaultDir } = config;
  const pageSizes: readonly number[] = config.pageSizes ?? DEFAULT_PAGE_SIZES;
  const defaultPageSize = config.defaultPageSize ?? 50;
  const searchParams = useSearchParams();
  const pathname = usePathname();
  const router = useRouter();

  const parse = useCallback(
    (params: URLSearchParams | { get(name: string): string | null }) => {
      const rawSort = params.get("sort");
      const sort = sortKeys.find((k) => k === rawSort) ?? defaultSort;
      const rawDir = params.get("dir");
      const dir: SortDir = rawDir === "asc" || rawDir === "desc" ? rawDir : defaultDir[sort];
      const rawPage = params.get("page") ?? "";
      const page = /^[1-9]\d{0,8}$/.test(rawPage) ? Number(rawPage) : 1;
      const rawSize = Number(params.get("size"));
      const pageSize = pageSizes.includes(rawSize) ? rawSize : defaultPageSize;
      return { sort, dir, page, pageSize };
    },
    [sortKeys, defaultSort, defaultDir, pageSizes, defaultPageSize],
  );

  const state = useMemo(() => parse(searchParams), [parse, searchParams]);

  const hrefFor = useCallback(
    (patch: ListParamsPatch, { resetPage = true }: { resetPage?: boolean } = {}) => {
      const next = new URLSearchParams(searchParams.toString());
      for (const [name, value] of Object.entries(patch)) {
        if (value === null || value === undefined || value === "") next.delete(name);
        else next.set(name, String(value));
      }
      if (resetPage && !("page" in patch)) next.delete("page");
      // Leave defaults out of the URL so the default view has a clean address.
      const parsed = parse(next);
      if (next.get("sort") === defaultSort) next.delete("sort");
      if (next.get("dir") === defaultDir[parsed.sort]) next.delete("dir");
      if (next.get("page") === "1") next.delete("page");
      if (next.get("size") === String(defaultPageSize)) next.delete("size");
      const qs = next.toString();
      return qs ? `${pathname}?${qs}` : pathname;
    },
    [searchParams, pathname, parse, defaultSort, defaultDir, defaultPageSize],
  );

  const update = useCallback(
    (patch: ListParamsPatch, options?: { resetPage?: boolean }) => {
      // replace, not push: Back keeps pointing at the page the user came from.
      router.replace(hrefFor(patch, options), { scroll: false });
    },
    [router, hrefFor],
  );

  const sortBy = useCallback(
    (key: K) => {
      const dir: SortDir = key === state.sort ? (state.dir === "asc" ? "desc" : "asc") : defaultDir[key];
      update({ sort: key, dir });
    },
    [state.sort, state.dir, defaultDir, update],
  );

  return {
    get: (name: string) => searchParams.get(name) ?? "",
    ...state,
    pageSizes,
    skip: (state.page - 1) * state.pageSize,
    sorted: state.sort !== defaultSort || state.dir !== defaultDir[defaultSort],
    update,
    sortBy,
    hrefFor: (patch: ListParamsPatch) => hrefFor(patch),
  };
}
