export interface Producer { send(topic: string, message: string): Promise<void> }

export async function publishOrder(producer: Producer, orderId: string, total: number): Promise<void> {
  const body = JSON.stringify({ orderId, total });
  await producer.send("orders", body);
}
