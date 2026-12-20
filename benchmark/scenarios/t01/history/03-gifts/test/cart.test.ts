import { expect, test } from "@jest/globals";
import { addGift, addItem, cartTotal } from "../src/cart";

test("total of several products", () => {
  const cart = addItem(addItem([], { sku: "TEA", price: 4.5 }, 2), { sku: "CUP", price: 3.25 });
  expect(cartTotal(cart)).toBe(12.25);
});

test("empty cart costs nothing", () => {
  expect(cartTotal([])).toBe(0);
});

test("a gift message adds the wrapping fee", () => {
  const cart = addGift(addItem([], { sku: "TEA", price: 4.5 }), "Happy birthday");
  expect(cartTotal(cart)).toBe(7);
});
