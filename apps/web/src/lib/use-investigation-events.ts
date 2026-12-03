"use client";

import { HttpTransportType, HubConnectionBuilder, HubConnectionState, LogLevel } from "@microsoft/signalr";
import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { IncidentEvent } from "@/lib/types";

export type LiveState = "connecting" | "live" | "reconnecting" | "offline";

interface Timeline {
  events: IncidentEvent[];
  live: LiveState;
  error: string | null;
}

function merge(current: IncidentEvent[], incoming: IncidentEvent[]): IncidentEvent[] {
  const byId = new Map(current.map((e) => [e.id, e]));
  for (const e of incoming) byId.set(e.id, e);
  return [...byId.values()].sort((a, b) => a.sequence - b.sequence);
}

/**
 * Persisted events for one investigation, kept live over SignalR.
 * The REST history is the source of truth. SignalR only signals that something new exists:
 * after every (re)connect the hook fetches everything after the last sequence it holds, and
 * duplicates from at-least-once delivery are removed by event id.
 */
export function useInvestigationEvents(investigationId: string | null): Timeline {
  const [state, setState] = useState<Timeline>({ events: [], live: "connecting", error: null });

  useEffect(() => {
    if (!investigationId) return;
    let disposed = false;
    let lastSequence = 0;

    const apply = (incoming: IncidentEvent[]) => {
      if (disposed || incoming.length === 0) return;
      setState((s) => {
        const events = merge(s.events, incoming);
        lastSequence = events.length > 0 ? events[events.length - 1].sequence : 0;
        return { ...s, events };
      });
    };

    const catchUp = async () => {
      try {
        apply(await api<IncidentEvent[]>(`/investigations/${investigationId}/events?afterSequence=${lastSequence}`));
        if (!disposed) setState((s) => ({ ...s, error: null }));
      } catch (e) {
        if (!disposed) setState((s) => ({ ...s, error: e instanceof Error ? e.message : "Could not load events." }));
      }
    };

    const connection = new HubConnectionBuilder()
      .withUrl("/api/hubs/investigations", {
        // WebSockets first; Server-Sent Events and long polling work through any HTTP proxy.
        transport: HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling,
      })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build();

    connection.on("investigationEvent", (e: IncidentEvent) => {
      if (e.investigationId === investigationId) apply([e]);
    });
    connection.onreconnecting(() => !disposed && setState((s) => ({ ...s, live: "reconnecting" })));
    connection.onreconnected(async () => {
      await connection.invoke("JoinInvestigation", investigationId);
      if (!disposed) setState((s) => ({ ...s, live: "live" }));
      await catchUp();
    });
    connection.onclose(() => !disposed && setState((s) => ({ ...s, live: "offline" })));

    void (async () => {
      await catchUp(); // history first, so the timeline renders even if live updates are unavailable
      try {
        await connection.start();
        await connection.invoke("JoinInvestigation", investigationId);
        if (!disposed) setState((s) => ({ ...s, live: "live" }));
        await catchUp(); // anything persisted between the first fetch and joining the group
      } catch {
        if (!disposed) setState((s) => ({ ...s, live: "offline" }));
      }
    })();

    return () => {
      disposed = true;
      if (connection.state !== HubConnectionState.Disconnected) void connection.stop();
    };
  }, [investigationId]);

  return state;
}
