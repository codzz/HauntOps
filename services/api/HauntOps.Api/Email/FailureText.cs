using System.Net.Sockets;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace HauntOps.Api.Email;

/// <summary>A delivery problem that HauntOps found itself. The message is our own fixed text, so it is safe to log.</summary>
public sealed class DeliveryException(string message) : Exception(message);

/// <summary>
/// Describes a failure for the log. Exception messages can hold a mail server's answer, which may contain addresses or
/// line breaks, so only the exception types and their codes are used.
/// </summary>
public static class FailureText
{
    private const int MaxCauses = 4;

    public static string Describe(Exception ex)
    {
        var causes = new List<string>();
        for (var e = ex; e is not null && causes.Count < MaxCauses; e = e.InnerException) causes.Add(One(e));
        return string.Join(", caused by ", causes);
    }

    /// <summary>
    /// Like <see cref="Describe"/>, for a failed email: adds a hint and which mail server was used. Host, port and
    /// security are the administrator's own settings.
    /// </summary>
    public static string DescribeEmail(Exception ex, EmailSettings settings)
    {
        if (ex is DeliveryException) return ex.Message;
        var hint = ex switch
        {
            NotSupportedException => " The mail server does not offer something the settings need: STARTTLS, or sign-in when a user name is set.",
            SslHandshakeException => " No secure connection: the certificate was not accepted, or HAUNTOPS_SMTP_SECURITY does not fit this port.",
            TimeoutException or OperationCanceledException => " The mail server did not answer in time.",
            _ => ""
        };
        return $"{Describe(ex)}.{hint} Mail server: {settings.Host}:{settings.Port}, {(settings.ImplicitTls ? "tls" : "starttls")}.";
    }

    // Full type names: MailKit's AuthenticationException is a refused sign-in, .NET's is a TLS problem.
    private static string One(Exception ex) => ex switch
    {
        DeliveryException => ex.Message,
        SmtpCommandException smtp => $"{ex.GetType().FullName} ({smtp.ErrorCode}, SMTP status {(int)smtp.StatusCode})",
        SocketException socket => $"{ex.GetType().FullName} ({socket.SocketErrorCode})",
        HttpRequestException http => $"{ex.GetType().FullName} ({http.HttpRequestError})",
        _ => ex.GetType().FullName ?? ex.GetType().Name
    };
}
