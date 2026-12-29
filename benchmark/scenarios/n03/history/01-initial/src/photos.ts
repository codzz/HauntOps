export interface ObjectStore {
  put(key: string, body: Uint8Array): Promise<void>;
}

export async function uploadPhoto(store: ObjectStore, product: string, name: string, body: Uint8Array): Promise<string> {
  const key = `photos/${product}/${name.toLowerCase()}`;
  await store.put(key, body);
  return key;
}
