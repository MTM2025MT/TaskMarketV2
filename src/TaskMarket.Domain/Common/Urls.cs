namespace TaskMarket.Domain.Common;

public static class Urls
{
    /// <summary>An absolute http or https URL.</summary>
    public static bool IsHttp(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
