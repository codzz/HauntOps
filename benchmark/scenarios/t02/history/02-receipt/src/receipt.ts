import { Order } from "./repository";

export function receiptLine(order: Order): string {
  return `Order ${order.id}: ${order.total.toFixed(2)}`;
}
