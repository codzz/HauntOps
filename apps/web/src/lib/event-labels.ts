// Readable names for event types. Unknown types are shown as their raw type name, never hidden.
const labels: Record<string, string> = {
  "investigation.queued": "Investigation queued",
};

export function eventLabel(type: string): string {
  return labels[type] ?? type;
}
