export interface TaxApi { rate(country: string): Promise<number> }

export async function taxFor(api: TaxApi, country: string, amount: number): Promise<number> {
  const rate = await api.rate(country);
  return Math.round(amount * rate * 100) / 100;
}
