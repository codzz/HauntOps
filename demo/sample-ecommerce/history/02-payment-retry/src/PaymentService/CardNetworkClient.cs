namespace PaymentService;

public class CardNetworkClient(HttpClient http)
{
    public async Task<bool> AuthorizeAsync(string orderId, decimal amount, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await http.PostAsJsonAsync("/authorize", new { orderId, amount }, ct);
                return response.IsSuccessStatusCode;
            }
            catch (TaskCanceledException) when (attempt < 2)
            {
                // One retry on timeout; the network is slow at peak hours.
            }
        }
    }
}