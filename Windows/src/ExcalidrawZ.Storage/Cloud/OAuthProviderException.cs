using System.Globalization;
using System.Text.RegularExpressions;

namespace ExcalidrawZ.Storage.Cloud;

/// <summary>Provider diagnostics, without the callback URL, PKCE verifier or tokens.</summary>
public sealed class OAuthProviderException : IOException
{
    public string ErrorCode { get; }
    public string Diagnostics { get; }

    private OAuthProviderException(string stage, string error, string description, int? status)
        : base(stage == "Authorization callback"
            ? $"The account provider rejected authorization ({error}). Open Details for the reason."
            : $"The account provider could not finish the connection ({error}). Open Details for the reason.")
    {
        ErrorCode = error;
        Diagnostics = $"Stage: {stage}\nError: {error}" +
            (status is { } value ? "\nHTTP status: " + value.ToString(CultureInfo.InvariantCulture) : "") +
            (description.Length > 0 ? "\n\n" + description : "");
    }

    internal static OAuthProviderException Create(string stage, string? error, string? description,
        IEnumerable<string> sensitiveValues, int? status = null)
    {
        string safeError = error is { Length: > 0 and <= 64 } && error.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? error : "unknown_error";
        string text = description ?? "";
        foreach (string sensitive in sensitiveValues.Where(value => value.Length > 0).OrderByDescending(value => value.Length))
            text = text.Replace(sensitive, "[redacted]", StringComparison.Ordinal);
        if (text.Length > 8192) text = text[..8192];
        // Providers sometimes echo request URLs or credentials in their error text.
        // Keep only diagnostic prose; never expose an activation URI or token query.
        text = Regex.Replace(text, @"\b[a-z][a-z0-9+.-]*://[^\s<>""']+", "[link omitted]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        text = Regex.Replace(text, @"\b(code|access_token|refresh_token|id_token|client_secret|code_verifier|code_challenge|state)\s*[:=]\s*[^\s&""']+",
            "$1=[redacted]", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        text = Regex.Replace(text, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        return new(stage, safeError, text.Length > 2048 ? text[..2048] + "…" : text, status);
    }
}
