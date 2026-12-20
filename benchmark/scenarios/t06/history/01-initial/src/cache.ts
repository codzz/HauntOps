export interface CacheClient { get(key: string): Promise<string | null> }

export async function cachedPrice(client: CacheClient, sku: string, load: () => Promise<number>): Promise<number> {
  const hit = await client.get(`price:${sku}`);
  return hit !== null ? Number(hit) : load();
}
