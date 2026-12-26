namespace Quotes.Bff;

// Settings for the upstream Week-1 Quotes API. Validated at startup so a bad value stops
// the container instead of failing on the first request.
public sealed class QuotesApiOptions
{
    public const string SectionName = "QuotesApi";

    public string BaseUrl { get; set; } = string.Empty;

    // Application ID URI plus "/.default": the Managed Identity token request.
    public string Scope { get; set; } = string.Empty;

    // Upper bound for one upstream call. Covers a cold start of the API (minReplicas 0).
    public int TimeoutSeconds { get; set; } = 60;

    public static bool IsValid(QuotesApiOptions o) =>
        IsAllowedBaseUrl(o.BaseUrl) &&
        o.Scope.EndsWith("/.default", StringComparison.Ordinal) &&
        Uri.IsWellFormedUriString(o.Scope, UriKind.Absolute) &&
        o.TimeoutSeconds is >= 1 and <= 120;

    // https only; plain http is accepted for loopback so local development works.
    private static bool IsAllowedBaseUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) &&
        uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query);
}

public sealed class CorsSettings
{
    public const string SectionName = "Cors";

    // Exact origins (scheme + host + optional port). No wildcards.
    public string[] AllowedOrigins { get; set; } = [];

    public static bool IsValidOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) &&
        uri.AbsolutePath == "/" && !value.EndsWith('/') && !value.Contains('*');
}
