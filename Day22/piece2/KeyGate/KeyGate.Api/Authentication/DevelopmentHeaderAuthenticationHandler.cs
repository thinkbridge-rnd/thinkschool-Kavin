using System.Security.Claims;
using System.Text.Encodings.Web;
using KeyGate.Access;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace KeyGate.Api.Authentication;

// DEVELOPMENT ONLY. Lets a developer exercise the management endpoints by hand before real
// authentication (JWT bearer) exists: the caller simply states who it is in a header.
//
//   X-Developer-Id: <a GUID>      becomes the developer_id claim
//
// That is not authentication. Anyone who can send the header can act as any developer, so
// Program.cs registers this scheme ONLY when ASPNETCORE_ENVIRONMENT is exactly "Development".
// In every other environment it does not exist and the host stays fail-closed (see
// NoIdentityAuthenticationHandler). Never widen that condition, and never use this scheme
// for a deployed service. It is replaced by JWT bearer authentication in a later phase.
internal sealed class DevelopmentHeaderAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "KeyGateDevelopmentHeader";
    public const string DeveloperHeader = "X-Developer-Id";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // A missing, malformed or empty id authenticates nobody, so the request gets 401.
        if (!Guid.TryParse(Request.Headers[DeveloperHeader].ToString(), out var developerId)
            || developerId == Guid.Empty)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(
            [new Claim(AccessModule.DeveloperIdClaim, developerId.ToString())],
            SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
