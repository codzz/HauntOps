export function addToWishlist(list: string[], sku: string): string[] {
  return list.includes(sku) ? list : [...list, sku];
}
