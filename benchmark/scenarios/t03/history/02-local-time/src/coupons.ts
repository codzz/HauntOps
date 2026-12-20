export interface Coupon { code: string; validUntil: string } // validUntil: "YYYY-MM-DD", the last valid day

export function isExpired(coupon: Coupon, now: Date): boolean {
  const [y, m, d] = coupon.validUntil.split("-").map(Number);
  const lastDay = new Date(y, m - 1, d);
  return now.getTime() > lastDay.getTime();
}
