import { expect, test } from "@jest/globals";
import { footer } from "../src/footer";
import { pricePage } from "../src/page";
import { rateFor } from "../src/rates";

const api = { get: async () => ({ status: 200, rate: 1 }) };

test("every item is on the page", async () => {
  const lines = await pricePage(api, [{ name: "Lamp", euros: 10 }, { name: "Chair", euros: 20 }], "USD");
  expect(lines).toHaveLength(2);
  expect(lines[0]).toContain("Lamp: 10.00");
});

test("a failed rate is an error", async () => {
  await expect(rateFor({ get: async () => ({ status: 500, rate: 0 }) }, "USD")).rejects.toThrow("500");
});

test("the footer shows the year", () => {
  expect(footer(2026)).toContain("2026");
});
