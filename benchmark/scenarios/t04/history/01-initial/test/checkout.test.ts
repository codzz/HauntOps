import { expect, test } from "@jest/globals";
import { startCheckout } from "../src/checkout";

test("classic checkout carries the basket total", () => {
  expect(startCheckout({ total: 20 }, false)).toBe("classic:20.00");
});
