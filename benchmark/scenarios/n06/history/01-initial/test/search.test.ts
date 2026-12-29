import { expect, test } from "@jest/globals";
import { indexProduct } from "../src/indexer";
import { searchQuery } from "../src/query";

test("a product is indexed by its id", async () => {
  const calls: unknown[][] = [];
  await indexProduct({ index: async (...args: unknown[]) => void calls.push(args) }, { id: "p-1", name: "Lamp" });
  expect(calls).toEqual([["products", "p-1", { name: "Lamp" }]]);
});

test("a search looks at the name", () => {
  expect(searchQuery("lamp")).toEqual({ match: { name: "lamp" } });
});
