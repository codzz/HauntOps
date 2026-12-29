export interface SearchClient {
  index(name: string, id: string, body: object): Promise<void>;
}

export interface Product {
  id: string;
  name: string;
}

export async function indexProduct(client: SearchClient, product: Product): Promise<void> {
  await client.index("products", product.id, { name: product.name.trim() });
}
