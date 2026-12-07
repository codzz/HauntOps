using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace HauntOps.Api.Email;

public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Sends account emails (reset, invitation, email change). Only used when <see cref="EmailSettings.IsConfigured"/>.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>
/// SMTP settings from the environment. Email is sent only when a host and a sender address are set. TLS is required:
/// "starttls" (default, usually port 587) or "tls" (implicit, usually port 465).
/// </summary>
public sealed class EmailSettings
{
    public string? Host { get; init; }
    public int Port { get; init; }
    public bool ImplicitTls { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? From { get; init; }
    /// <summary>The address people use to reach HauntOps, for links in emails. Without it no link can be built.</summary>
    public string? PublicUrl { get; init; }
    /// <summary>Why email is off although a host was set, for the log at startup.</summary>
    public string? Problem { get; init; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From) && Problem is null;

    public static EmailSettings FromConfiguration(IConfiguration config)
    {
        var host = config["HAUNTOPS_SMTP_HOST"]?.Trim();
        var security = (config["HAUNTOPS_SMTP_SECURITY"] ?? "starttls").Trim().ToLowerInvariant();
        var from = config["HAUNTOPS_SMTP_FROM"]?.Trim();
        string? problem = null;
        if (security is not ("starttls" or "tls"))
            problem = "HAUNTOPS_SMTP_SECURITY must be starttls or tls; email is off.";
        else if (!string.IsNullOrEmpty(from) && !System.Net.Mail.MailAddress.TryCreate(from, out _))
            problem = "HAUNTOPS_SMTP_FROM is not an email address; email is off.";
        var implicitTls = security == "tls";
        var port = int.TryParse(config["HAUNTOPS_SMTP_PORT"], out var p) && p is > 0 and < 65536 ? p : implicitTls ? 465 : 587;
        var publicUrl = config["HAUNTOPS_PUBLIC_URL"]?.Trim();
        if (!string.IsNullOrEmpty(publicUrl) &&
            !(Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
            publicUrl = null;
        return new EmailSettings
        {
            Host = string.IsNullOrEmpty(host) ? null : host, Port = port, ImplicitTls = implicitTls,
            Username = config["HAUNTOPS_SMTP_USERNAME"], Password = config["HAUNTOPS_SMTP_PASSWORD"],
            From = string.IsNullOrEmpty(from) ? null : from, PublicUrl = publicUrl,
            Problem = string.IsNullOrEmpty(host) ? null : problem
        };
    }
}

public sealed class SmtpEmailSender(EmailSettings settings, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (!settings.IsConfigured) throw new InvalidOperationException("Email is not configured.");
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(settings.From!));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.Body };

        using var client = new SmtpClient { Timeout = 10_000 };
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port,
                settings.ImplicitTls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, ct);
            if (!string.IsNullOrEmpty(settings.Username))
                await client.AuthenticateAsync(settings.Username, settings.Password ?? "", ct);
            await ((MailKit.IMailTransport)client).SendAsync(new MailKit.SendRequest(mime), ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The recipient and subject are enough to find the message; the body holds a link and is never logged.
            logger.LogWarning("Email to {To} ({Subject}) was not sent: {Error}", message.To, message.Subject, ex.Message);
            throw;
        }
    }
}
