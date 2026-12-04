"use client";

import { useSyncExternalStore } from "react";

function subscribe(onChange: () => void) {
  // The snapshot only changes once a minute, so React re-renders subscribers once a minute at most.
  const id = window.setInterval(onChange, 30_000);
  return () => window.clearInterval(id);
}

const minuteNow = () => Math.floor(Date.now() / 60_000) * 60_000;

/**
 * The current time rounded down to the minute, in milliseconds. It is 0 on the server and during hydration,
 * so markup that depends on the time zone or the clock never mismatches; callers show nothing until it is set.
 */
export function useMinute(): number {
  return useSyncExternalStore(subscribe, minuteNow, () => 0);
}
