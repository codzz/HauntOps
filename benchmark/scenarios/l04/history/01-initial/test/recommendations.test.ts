import { expect, test } from "@jest/globals";
import { recommendationsFor } from "../src/recommendations";

test("returns the recommended items", async () => {
  const call = async () => ({ status: 200, statusText: "OK", items: ["a", "b"] });
  await expect(recommendationsFor(call, "u-1")).resolves.toEqual(["a", "b"]);
});
