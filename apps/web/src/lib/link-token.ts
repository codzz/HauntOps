"use client";

import { useEffect, useRef, useState } from "react";

/**
 * The token from an emailed or shared link (".../reset-password#token=..."). It is in the fragment, so it never reaches
 * a server log. It is removed from the address bar once read, so it is not left in the history or a screenshot.
 * Undefined while reading, null when the link has no token.
 */
export function useLinkToken(): string | null | undefined {
  const [token, setToken] = useState<string | null | undefined>(undefined);
  // Kept across the second effect run in development, which would otherwise find the address bar already cleared.
  const read = useRef<string | null | undefined>(undefined);
  useEffect(() => {
    if (read.current === undefined) {
      read.current = new URLSearchParams(window.location.hash.slice(1)).get("token") || null;
      if (read.current) window.history.replaceState(null, "", window.location.pathname + window.location.search);
    }
    // Read once from the address bar after mounting; there is no external store to subscribe to.
    setToken(read.current);
  }, []);
  return token;
}
