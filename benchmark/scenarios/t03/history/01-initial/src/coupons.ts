export interface Coupon { code: string; validUntil: string } // validUntil: "YYYY-MM-DD", the last valid day, in UTC

export function isExpired(coupon: Coupon, now: Date): boolean {
  const today = now.toISOString().slice(0, 10);
  return today > coupon.validUntil;
}
