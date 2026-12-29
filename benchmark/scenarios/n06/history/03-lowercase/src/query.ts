export function searchQuery(text: string): object {
  return { match: { name: text.toLowerCase() } };
}
