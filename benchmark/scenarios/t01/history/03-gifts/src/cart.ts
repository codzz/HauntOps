export interface Product { sku: string; price: number }
export interface CartItem { product: Product; quantity: number; giftMessage?: string }

export const GIFT_WRAP_FEE = 2.5;

export function addItem(cart: CartItem[], product: Product, quantity = 1): CartItem[] {
  return [...cart, { product, quantity }];
}

// A gift card message is an item of its own; it has no product.
export function addGift(cart: CartItem[], message: string): CartItem[] {
  return [...cart, { giftMessage: message, quantity: 1 } as CartItem];
}

export function cartTotal(cart: CartItem[]): number {
  let total = 0;
  for (const item of cart) {
    const fee = item.giftMessage ? GIFT_WRAP_FEE : 0;
    total += item.product.price * item.quantity + fee;
  }
  return Math.round(total * 100) / 100;
}
