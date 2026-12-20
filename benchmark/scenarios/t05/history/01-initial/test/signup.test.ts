import { expect, test } from "@jest/globals";
import { handleSignup } from "../src/signup";

test("accepts an ordinary address", () => {
  expect(handleSignup({ email: "ada@example.test", name: "Ada" }).email).toBe("ada@example.test");
});

test("accepts plus addressing", () => {
  expect(handleSignup({ email: "ada+shop@example.test", name: "Ada" }).email).toBe("ada+shop@example.test");
});

test("rejects text without an at sign", () => {
  expect(() => handleSignup({ email: "ada.example.test", name: "Ada" })).toThrow("invalid email");
});
