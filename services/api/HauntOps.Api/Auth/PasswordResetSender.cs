using System.Collections.Concurrent;
using System.Threading.Channels;
using HauntOps.Api.Email;
using HauntOps.Infrastructure.Persistence;

namespace HauntOps.Api.Auth;

/// <summary>
/// Addresses that asked for a password reset, waiting for <see cref="PasswordResetSender"/>. The request only adds the
/// address, whether or not it has an account, so the time it takes says nothing about accounts. In memory: a restart
/// loses what is waiting, and the person asks again.
/// </summary>
public sealed class PasswordResetQueue(ILogger<PasswordResetQueue> logger)
{
    public const int Capacity = 200;

    private readonly Channel<string> _addresses =
        Channel.CreateBounded<string>(new BoundedChannelOptions(Capacity) { SingleReader = true });
    private readonly ConcurrentDictionary<string, bool> _pending = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds an address. One that is already waiting or being handled is not added again, so repeated requests can
    /// neither fill the queue nor flood a mailbox while the mail server is slow. When the queue is full, it is dropped.
    /// </summary>
    public void Add(string address)
    {
        if (!_pending.TryAdd(address, true)) return;
        if (_addresses.Writer.TryWrite(address)) return;
        _pending.TryRemove(address, out _);
        logger.LogWarning("A password reset request was dropped: {Capacity} are already waiting.", Capacity);
    }

    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken ct) => _addresses.Reader.ReadAllAsync(ct);

    /// <summary>The address was handled; it may be added again.</summary>
    public void Done(string address) => _pending.TryRemove(address, out _);
}

/// <summary>
/// Handles the queued password resets one at a time: finds the account and, when it can be reset, stores a token and
/// sends the email. A failure is logged without the address and never stops the ones after it.
/// </summary>
public sealed class PasswordResetSender(PasswordResetQueue queue, IServiceScopeFactory scopes, ILogger<PasswordResetSender> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var address in queue.ReadAllAsync(stoppingToken)) await HandleAsync(address, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: what is still waiting is dropped.
        }
    }

    private async Task HandleAsync(string address, CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            await RecoveryEndpoints.SendResetAsync(services.GetRequiredService<HauntOpsDbContext>(), services.GetRequiredService<EmailSettings>(),
                services.GetRequiredService<IEmailSender>(), logger, address, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("A password reset request failed: {Error}", FailureText.Describe(ex));
        }
        finally
        {
            queue.Done(address);
        }
    }
}
