namespace QuotesApi.Authorization;

// Named authorization policies. Endpoints refer to these names; they never check
// roles, scopes or claims themselves.
public static class AuthorizationPolicies
{
    // Claim-based: the caller must hold the application permission "quotes.edit".
    // Used on every quote and collection mutation (collections are curated lists
    // of quotes, so the same permission covers them).
    public const string CanEditQuotes = "can-edit-quotes";

    // Resource-based, custom requirement: the caller must own the quote.
    // Evaluated with IAuthorizationService after the quote has been loaded.
    public const string CanDeleteOwnQuote = "can-delete-own-quote";

    // Claim-based: an app-only Entra token (for example a Managed Identity) holding the
    // "Quotes.Read" application role. Used only on /api/service/*. Never grants writes.
    public const string CanReadQuotesAsService = "can-read-quotes-as-service";

    // Resource-based, custom requirement: the caller must own the collection.
    // Evaluated with IAuthorizationService after the collection has been loaded.
    public const string CanModifyOwnCollection = "can-modify-own-collection";
}

// Claims issued or derived by this API (not by Entra ID).
public static class QuotesClaimTypes
{
    // Application permission. Internal tokens carry it from TokenService; for Entra
    // tokens it is derived from "scp" or "roles" after successful validation.
    public const string Permission = "permission";
}

public static class QuotesPermissions
{
    public const string Edit = "quotes.edit";

    // Derived only for app-only Entra tokens with the read role. Separate from Edit,
    // so a reader can never satisfy can-edit-quotes.
    public const string ServiceRead = "quotes.service-read";
}

// Claims issued by Microsoft Entra ID that this API reads.
public static class EntraClaimTypes
{
    public const string Scope = "scp";        // delegated permissions, one space-separated string
    public const string Roles = "roles";      // application permissions, one claim per role
    public const string TenantId = "tid";
    public const string ObjectId = "oid";     // user or service principal object ID
    public const string Version = "ver";
    public const string AuthorizedParty = "azp"; // client app that requested the token
}
