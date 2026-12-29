import { RatesApi, rateFor } from "./rates";

export interface Item {
  name: string;
  euros: number;
}

export async function pricePage(api: RatesApi, items: Item[], currency: string): Promise<string[]> {
  return Promise.all(
    items.map(async (item) => `${item.name}: ${(item.euros * (await rateFor(api, currency))).toFixed(2)} ${currency}`),
  );
}
