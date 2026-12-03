"use client";

import { useCallback, useEffect, useState } from "react";
import { api } from "@/lib/api";

export interface ApiState<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => void;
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
 */
export function useApi<T>(path: string | null, refreshKey: string | number = ""): ApiState<T> {
  const [nonce, setNonce] = useState(0);
  const [settled, setSettled] = useState<Settled<T> | null>(null);
  const key = `${path}#${refreshKey}:${nonce}`;

  useEffect(() => {
    if (path === null) return;
    let cancelled = false;
    api<T>(path)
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
  const stale = !current && settled && settled.key.startsWith(`${path}#`) ? settled : null;
  return {
    data: current?.data ?? stale?.data ?? null,
    error: current?.error ?? null,
    loading: path !== null && current === null,
    reload,
  };
}
