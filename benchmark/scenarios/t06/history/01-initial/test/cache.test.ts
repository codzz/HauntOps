import { expect, test } from "@jest/globals";
import { cachedPrice } from "../src/cache";

test("uses the cached price", async () => {
  await expect(cachedPrice({ get: async () => "9.5" }, "A", async () => 1)).resolves.toBe(9.5);
});

test("loads on a miss", async () => {
  await expect(cachedPrice({ get: async () => null }, "A", async () => 3)).resolves.toBe(3);
});
