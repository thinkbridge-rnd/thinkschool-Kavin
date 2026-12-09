namespace QuotesApi.Services;

// Bound from "AuthenticationErrors". Controls whether a rejected token's 401 response
// includes error_description (for example "The audience '...' is invalid") in its
// WWW-Authenticate header. The description helps while learning and debugging, but
// in production it tells an attacker exactly which check failed.
//
// Not named "Authentication": ASP.NET Core already reads that section for its own
// scheme settings (Authentication:Schemes:...).
public sealed class AuthenticationErrorOptions
{
    public const string SectionName = "AuthenticationErrors";

    // null (the default): details only in the Development environment.
    public bool? IncludeDetails { get; set; }

    public bool ShouldIncludeDetails(IHostEnvironment environment) =>
        IncludeDetails ?? environment.IsDevelopment();
}
