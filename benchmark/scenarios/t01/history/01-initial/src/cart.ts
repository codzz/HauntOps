export interface Product { sku: string; price: number }
export interface CartItem { product: Product; quantity: number }

export function addItem(cart: CartItem[], product: Product, quantity = 1): CartItem[] {
  return [...cart, { product, quantity }];
}

export function cartTotal(cart: CartItem[]): number {
  let total = 0;
  for (const item of cart) {
    total += item.product.price * item.quantity;
  }
  return Math.round(total * 100) / 100;
}
