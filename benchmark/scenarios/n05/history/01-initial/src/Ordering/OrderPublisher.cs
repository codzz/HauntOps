namespace Ordering;

public interface IChannel
{
    void Publish(string queue, string body);
}

public sealed class OrderPublisher(IChannel channel)
{
    public void Publish(string orderId) => channel.Publish("orders", $"{{\"order\":\"{orderId}\"}}");
}
