import { Order, OrderRepository } from "./repository";

export async function saveOrder(repo: OrderRepository, order: Order): Promise<string> {
  repo.insert(order);
  return order.id;
}
