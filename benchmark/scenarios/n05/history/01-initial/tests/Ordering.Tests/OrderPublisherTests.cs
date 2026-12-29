using Ordering;
using Xunit;

public class OrderPublisherTests
{
    private sealed class Channel : IChannel
    {
        public List<(string Queue, string Body)> Sent { get; } = [];
        public void Publish(string queue, string body) => Sent.Add((queue, body));
    }

    [Fact]
    public void An_order_goes_to_the_orders_queue()
    {
        var channel = new Channel();
        new OrderPublisher(channel).Publish("o-1");
        Assert.Equal(("orders", "{\"order\":\"o-1\"}"), Assert.Single(channel.Sent));
    }
}
