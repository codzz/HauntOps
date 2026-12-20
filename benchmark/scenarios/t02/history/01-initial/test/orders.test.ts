import { expect, test } from "@jest/globals";
import { saveOrder } from "../src/orders";
import { Order, OrderRepository } from "../src/repository";

const order: Order = { id: "o-1", total: 12 };

test("returns the id of a saved order", async () => {
  const saved: Order[] = [];
  const repo: OrderRepository = { insert: async (o) => { saved.push(o); } };
  await expect(saveOrder(repo, order)).resolves.toBe("o-1");
  expect(saved).toEqual([order]);
});

test("reports a failed insert to the caller", async () => {
  const repo: OrderRepository = { insert: async () => { throw new Error("duplicate key"); } };
  await expect(saveOrder(repo, order)).rejects.toThrow("duplicate key");
});
