import { expect, test } from "@jest/globals";
import { addItem, cartTotal } from "../src/cart";

test("total of several products", () => {
  const cart = addItem(addItem([], { sku: "TEA", price: 4.5 }, 2), { sku: "CUP", price: 3.25 });
  expect(cartTotal(cart)).toBe(12.25);
});

test("empty cart costs nothing", () => {
  expect(cartTotal([])).toBe(0);
});
