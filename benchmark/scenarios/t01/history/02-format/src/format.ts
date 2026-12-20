export function formatPrice(value: number, currency = "EUR"): string {
  return `${value.toFixed(2)} ${currency}`;
}
