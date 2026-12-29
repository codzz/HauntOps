export interface RatesApi {
  get(currency: string): Promise<{ status: number; rate: number }>;
}

export async function rateFor(api: RatesApi, currency: string): Promise<number> {
  const answer = await api.get(currency);
  if (answer.status !== 200) {
    throw new Error(`exchange rate service answered ${answer.status}${answer.status === 429 ? " Too Many Requests" : ""}`);
  }
  return answer.rate;
}
