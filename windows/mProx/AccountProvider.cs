namespace MProx;

internal sealed record AccountProvider(string Id, string Label, string Vendor, string[] AuthorizationHosts)
{
    internal static readonly AccountProvider Codex = new("codex", "ChatGPT", "OpenAI", ["auth.openai.com", "auth0.openai.com"]);
    internal static readonly AccountProvider Claude = new("claude", "Claude", "Claude", ["claude.ai"]);
    internal static AccountProvider For(string id) => id switch {
        "codex" => Codex, "claude" => Claude,
        _ => throw new InvalidOperationException("Desktop sign-in supports ChatGPT and Claude accounts.") };

    internal Uri ValidateAuthorization(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length > 0 || !AuthorizationHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Proxy returned an unexpected {Vendor} authorization address.");
        return uri;
    }

    internal object Callback(string value, string state)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.UserInfo.Length > 0 || !new[] { "localhost", "127.0.0.1", "[::1]" }.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Paste the localhost callback URL from {Vendor}.");
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (query["state"] != state || string.IsNullOrWhiteSpace(query["code"]) && string.IsNullOrWhiteSpace(query["error"]))
            throw new InvalidDataException("This callback does not match the current sign-in. Use the URL from this sign-in window.");
        return new { provider = Id, redirect_url = uri.AbsoluteUri };
    }
}
