import { expect, test } from "@jest/globals";
import { isExpired } from "../src/coupons";

test("a coupon valid next month is not expired", () => {
  expect(isExpired({ code: "A", validUntil: "2026-12-31" }, new Date("2026-11-15T12:00:00Z"))).toBe(false);
});

test("a coupon from last year is expired", () => {
  expect(isExpired({ code: "A", validUntil: "2025-12-31" }, new Date("2026-11-15T12:00:00Z"))).toBe(true);
});
