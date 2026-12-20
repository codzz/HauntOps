export function expressFee(total: number): number {
  return total >= 50 ? 0 : 4.99;
}
