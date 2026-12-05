"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";

export interface ApiState<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => void;
}

export interface UseApiOptions<T> {
  /** Loads `path`; defaults to `api`. Read when a request starts, so an inline function does not refetch. */
  fetcher?: (path: string) => Promise<T>;
  /**
   * Keeps the last settled data for any path visible while the next request is in flight (`loading` is true).
   * List views use it so the rows and pagination stay mounted while another page loads. Errors are never kept.
   */
  keepPrevious?: boolean;
}

interface Settled<T> {
  key: string;
  data: T | null;
  error: string | null;
}

/**
 * Fetches `path` from the API. Loading is derived: a request is in flight whenever the latest settled
 * result belongs to a different request key. Every screen can therefore render loading, error and data states.
 * Changing `refreshKey` refetches, for example when a persisted event says new data exists.
 * Responses for an older key are dropped, so a slow earlier request never replaces a newer one.
 */
export function useApi<T>(path: string | null, refreshKey: string | number = "", options?: UseApiOptions<T>): ApiState<T> {
  const [nonce, setNonce] = useState(0);
  const [settled, setSettled] = useState<Settled<T> | null>(null);
  const key = `${path}#${refreshKey}:${nonce}`;
  const fetcherRef = useRef(options?.fetcher);
  useEffect(() => {
    fetcherRef.current = options?.fetcher;
  });

  useEffect(() => {
    if (path === null) return;
    let cancelled = false;
    const load = fetcherRef.current ?? ((p: string) => api<T>(p));
    load(path)
      .then((data) => {
        if (!cancelled) setSettled({ key, data, error: null });
      })
      .catch((e: unknown) => {
        if (!cancelled) setSettled({ key, data: null, error: e instanceof Error ? e.message : "Something went wrong." });
      });
    return () => {
      cancelled = true;
    };
  }, [path, key]);

  const reload = useCallback(() => setNonce((n) => n + 1), []);
  const current = settled?.key === key ? settled : null;
  // While the same path reloads, keep showing the previous data instead of flashing an empty screen.
  // With keepPrevious, data from any earlier path is kept too.
  const stale =
    !current && settled && settled.error === null && (options?.keepPrevious || settled.key.startsWith(`${path}#`)) ? settled : null;
  return {
    data: current?.data ?? stale?.data ?? null,
    error: current?.error ?? null,
    loading: path !== null && current === null,
    reload,
  };
}
