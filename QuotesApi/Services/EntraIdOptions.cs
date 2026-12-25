namespace QuotesApi.Services;

// Bound from the "EntraId" configuration section. None of these values is a
// secret (Entra publishes tenant and client IDs in every token), but TenantId and
// ClientId still come from User Secrets or environment variables so that a
// particular tenant is not tied to the repository.
public sealed class EntraIdOptions
{
    public const string SectionName = "EntraId";

    // When false, only the internal JWT is accepted and nothing below is required.
    public bool Enabled { get; set; }

    // The Entra sign-in host. The public cloud is https://login.microsoftonline.com/.
    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    // A single tenant ID (a GUID). "common" and "organizations" are rejected: they
    // would accept tokens from any tenant, and the issuer could not be pinned.
    public string TenantId { get; set; } = string.Empty;

    // The client ID of the API's app registration ("Quotes API").
    public string ClientId { get; set; } = string.Empty;

    // The exact "aud" value required. Entra v2 access tokens always carry the API's
    // client ID here, even when the scope was requested as api://{clientId}/...,
    // so the default is ClientId.
    public string? Audience { get; set; }

    // Delegated permission (a user signed in): must appear in the "scp" claim.
    public string RequiredScope { get; set; } = "Quotes.Write";

    // Application permission (no user, app-only): must appear in the "roles" claim.
    public string RequiredAppRole { get; set; } = "Quotes.Write";

    // Application permission that lets an app-only caller (no user) read quotes through
    // /api/service/*. Deliberately separate from RequiredAppRole: it never grants edit.
    public string ReadAppRole { get; set; } = "Quotes.Read";

    // Client IDs (GUIDs) of the app registrations allowed to call this API, compared
    // with the token's "azp" claim. Required when Enabled: an empty list would let
    // any client app in the tenant that obtains Quotes.Write call the API.
    public List<string> AllowedClientIds { get; set; } = [];

    // Entra signs tokens with its own clock, so a small allowance is needed.
    public int ClockSkewSeconds { get; set; } = 120;

    // The audience actually enforced.
    public string EffectiveAudience => string.IsNullOrWhiteSpace(Audience) ? ClientId : Audience;

    // https://login.microsoftonline.com/{tenantId}/v2.0 : used for metadata discovery
    // (/.well-known/openid-configuration) and the signing keys (JWKS).
    public string Authority => $"{Instance.TrimEnd('/')}/{TenantId}/v2.0";

    // The "iss" claim of a v2 access token for this tenant: the same string as the
    // authority. v1 tokens use https://sts.windows.net/{tenantId}/ and are rejected.
    public string Issuer => Authority;

    public static bool IsGuid(string? value) => Guid.TryParseExact(value, "D", out _);

    public static bool IsHttpsUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
