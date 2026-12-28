import { expect, test } from "@jest/globals";
import { taxFor } from "../src/tax";

test("applies the country's rate", async () => {
  await expect(taxFor({ rate: async () => 0.2 }, "XX", 50)).resolves.toBe(10);
});
