using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace KeyGate.Api.Authentication;

// Placeholder until real developer authentication (JWT bearer) is added. It never
// authenticates anyone, so every endpoint that requires a developer answers 401: the
// default is closed. Tests replace this scheme with one that supplies the developer_id claim.
internal sealed class NoIdentityAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "KeyGateNoIdentity";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.NoResult());
}
