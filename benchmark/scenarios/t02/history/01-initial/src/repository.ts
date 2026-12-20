export interface Order { id: string; total: number }

export interface OrderRepository {
  insert(order: Order): Promise<void>;
}
