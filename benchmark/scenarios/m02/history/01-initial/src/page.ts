import { RatesApi, rateFor } from "./rates";

export interface Item {
  name: string;
  euros: number;
}

export async function pricePage(api: RatesApi, items: Item[], currency: string): Promise<string[]> {
  const rate = await rateFor(api, currency);
  return items.map((item) => `${item.name}: ${item.euros.toFixed(2)} EUR (rate ${rate})`);
}
