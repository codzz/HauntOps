namespace Ordering;

public interface IChannel
{
    void Publish(string queue, string body);
}

public sealed class OrderPublisher(IChannel channel)
{
    // Consumers read the order id only.
    public void Publish(string orderId) => channel.Publish("orders", $"{{\"order\":\"{orderId}\"}}");
}
