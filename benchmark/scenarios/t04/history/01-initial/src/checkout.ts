export interface Basket { total: number }

export function startClassicCheckout(basket: Basket): string {
  return `classic:${basket.total.toFixed(2)}`;
}

export function startNewCheckout(basket: Basket): string {
  throw new Error("Not implemented");
}

export function startCheckout(basket: Basket, newFlow: boolean): string {
  return newFlow ? startNewCheckout(basket) : startClassicCheckout(basket);
}
