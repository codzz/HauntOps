using System.Text;
using System.Text.RegularExpressions;

namespace HauntOps.Infrastructure.Security;

/// <summary>
/// Replaces secret-like values with a <c>[REDACTED:kind]</c> marker. A port of the worker's
/// <c>hauntops_worker/safety.py</c> <c>redact</c>: same patterns, same order, same markers. It exists so the API can
/// redact log text it reads directly from <c>log_records</c> (the matching-log endpoint). Both implementations are
/// pinned by the shared vectors in <c>testdata/detection-vectors.json</c>; change them together.
/// </summary>
/// <remarks>
/// The patterns spell out where Python's <c>re</c> and .NET differ, so plain .NET <c>\b</c>, <c>\s</c> and
/// <c>IgnoreCase</c> are not used:
/// <list type="bullet">
/// <item>Python's word characters are letters, digits and other numbers (Nd, Nl, No) and <c>_</c>. .NET <c>\w</c> also
/// counts combining marks and all connector punctuation and leaves out Nl/No, so word boundaries are built from
/// <see cref="Word"/>.</item>
/// <item>Python's <c>\s</c> also matches U+001C to U+001F.</item>
/// <item>Python's <c>(?i)</c> also folds <c>i</c> to U+0130/U+0131, <c>k</c> to U+212A and <c>s</c> to U+017F,
/// including inside <c>[a-z]</c> ranges.</item>
/// </list>
/// One known difference remains: .NET sees a character outside the BMP as two surrogates, which are never word
/// characters. Next to such a character (for example U+1D400) this redacts where Python would not, so the .NET side
/// errs towards redacting more. A pathological input that exceeds the match timeout throws rather than returning
/// unredacted text.
/// </remarks>
public static class SecretRedactor
{
    private const string Word = @"[\p{L}\p{Nd}\p{Nl}\p{No}_]";
    private const string Boundary = "(?:(?<=" + Word + ")(?!" + Word + ")|(?<!" + Word + ")(?=" + Word + "))";
    private const string Space = @"[\s\x1C-\x1F]";
    private const string SpaceChars = @"\s\x1C-\x1F";
    /// <summary>The extra characters Python's case-insensitive <c>[a-z]</c> or <c>[A-Z]</c> matches.</summary>
    private const string FoldExtras = @"\u0130\u0131\u017F\u212A";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>Python's case-insensitive [A-Za-z0-9_.-]: ASCII name characters plus the extra fold characters.</summary>
    private const string NameChars = "A-Za-z0-9_." + FoldExtras + "-";

    /// <summary>A key ending with a secret-like word, optionally followed by "_key"/"_value" (see safety.py).</summary>
    private static readonly Regex SecretKeyEnd = Build("(?:" + string.Join("|",
        Fold("password"), Fold("passwd"), Fold("secret"), Fold("token"),
        Fold("api") + "[_-]?" + Fold("key"), Fold("access") + "[_-]?" + Fold("key"), Fold("private") + "[_-]?" + Fold("key"),
        Fold("accountkey"), Fold("credential") + Fold("s") + "?") + ")" +
        "(?:[_.-]?(?:" + Fold("key") + "|" + Fold("value") + "))?$");

    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        ("private-key", Build(
            "-----BEGIN [A-Z ]*PRIVATE KEY-----.*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Singleline)),
        ("aws-access-key", Build(Boundary + "(?:AKIA|ASIA)[0-9A-Z]{16}" + Boundary)),
        ("github-token", Build(Boundary + "gh[pousr]_[A-Za-z0-9]{30,}" + Boundary)),
        ("github-token", Build(Boundary + "github_pat_[A-Za-z0-9_]{20,}")),
        ("gitlab-token", Build(Boundary + "glpat-[A-Za-z0-9_-]{20,}")),
        ("slack-token", Build(Boundary + "xox[abposr]-[A-Za-z0-9-]{10,}")),
        ("slack-webhook", Build(@"https://hooks\.slack\.com/services/[A-Za-z0-9/_-]+")),
        ("model-api-key", Build(Boundary + "sk-(?:ant-|proj-)?[A-Za-z0-9_-]{20,}")),
        ("google-api-key", Build(Boundary + "AIza[0-9A-Za-z_-]{30,}")),
        ("jwt", Build(Boundary + @"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}" + Boundary)),
        ("bearer-token", Build(
            Boundary + Fold("bearer") + Space + "+[A-Za-z0-9._~+/=" + FoldExtras + "-]{16,}")),
        ("basic-auth", Build(
            Boundary + "(" + Fold("authorization") + "[\"']?" + Space + "*[:=]" + Space + "*[\"']?" + Space + "*)" +
            Fold("basic") + Space + "+[A-Za-z0-9+/" + FoldExtras + "]{8,}={0,2}")),
        ("signature", Build(Boundary + Fold("sig") + "=[A-Za-z0-9%+/=_" + FoldExtras + "-]{8,}")),
        ("url-credentials", Build(
            Boundary + "([a-zA-Z" + FoldExtras + "][a-zA-Z0-9+." + FoldExtras + "-]{0,31}://)" +
            "[^" + SpaceChars + ":/@]+:[^" + SpaceChars + "@/]+@")),
    ];

    /// <summary>
    /// A key, optionally quoted as in JSON, then ':' or '='. The value is read only after a secret-like key, so an
    /// ordinary "failed: password=x" does not take "password=x" as its value and hide it (see safety.py).
    /// </summary>
    private static readonly Regex AssignmentKey = Build(
        "(?<![" + NameChars + "])([\"']?)([" + NameChars + "]{1,128})([\"']?)(" + Space + "*[:=]" + Space + "*)");

    /// <summary>A value that is already a marker stays as it is, so redacting twice changes nothing more.</summary>
    private static readonly Regex Marker = Build(@"\G\[REDACTED:[a-z-]+\]");

    private static readonly Regex AssignmentValue = Build(
        "\\G(?:\"[^\"]*\"|'[^']*'|[^" + SpaceChars + ";,&\"'}\\]]+)");

    /// <summary>Replace secret-like values with a [REDACTED:kind] marker. Apply before text is shown or stored.</summary>
    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = text;
        foreach (var (kind, pattern) in Patterns)
        {
            var marker = $"[REDACTED:{kind}]";
            result = kind switch
            {
                "url-credentials" => pattern.Replace(result, m => m.Groups[1].Value + marker + "@"),
                "basic-auth" => pattern.Replace(result, m => m.Groups[1].Value + marker),
                _ => pattern.Replace(result, _ => marker),
            };
        }
        return RedactAssignments(result);
    }

    /// <summary>Each scan moves past what it read, so the work stays linear in the text length.</summary>
    private static string RedactAssignments(string text)
    {
        var sb = new StringBuilder(text.Length);
        var pos = 0;
        for (var key = AssignmentKey.Match(text, pos); key.Success; key = AssignmentKey.Match(text, pos))
        {
            var keyEnd = key.Index + key.Length;
            sb.Append(text, pos, keyEnd - pos);
            var marker = Marker.Match(text, keyEnd);
            if (marker.Success)
            {
                sb.Append(marker.Value);
                pos = keyEnd + marker.Length;
                continue;
            }
            var value = AssignmentValue.Match(text, keyEnd);
            if (value.Success && IsSecretKey(key.Groups[2].Value, value.Value))
            {
                sb.Append("[REDACTED:assignment]");
                pos = value.Index + value.Length;
            }
            else
            {
                pos = keyEnd;
            }
        }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    /// <summary>"Pwd=" carries the password in SQL Server connection strings; "PWD=/app/src" is a working directory.</summary>
    private static bool IsSecretKey(string key, string value) =>
        string.Equals(key, "pwd", StringComparison.OrdinalIgnoreCase)
            ? !(value.StartsWith('/') || value.StartsWith('~'))
            : SecretKeyEnd.IsMatch(key);

    private static Regex Build(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.Compiled | RegexOptions.CultureInvariant, Timeout);

    /// <summary>Spell out Python's case-insensitive match of an ASCII word, letter by letter.</summary>
    private static string Fold(string word)
    {
        var sb = new StringBuilder();
        foreach (var c in word)
        {
            var lower = char.ToLowerInvariant(c);
            var extra = lower switch { 'i' => @"\u0130\u0131", 'k' => @"\u212A", 's' => @"\u017F", _ => "" };
            sb.Append('[').Append(lower).Append(char.ToUpperInvariant(c)).Append(extra).Append(']');
        }
        return sb.ToString();
    }
}
