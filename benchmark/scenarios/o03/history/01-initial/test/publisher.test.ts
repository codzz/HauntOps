import { expect, test } from "@jest/globals";
import { publishOrder } from "../src/publisher";

test("publishes the order as JSON", async () => {
  const sent: string[] = [];
  await publishOrder({ send: async (topic, message) => { sent.push(topic, message); } }, "o-1", 12);
  expect(sent).toEqual(["orders", JSON.stringify({ orderId: "o-1", total: 12 })]);
});
