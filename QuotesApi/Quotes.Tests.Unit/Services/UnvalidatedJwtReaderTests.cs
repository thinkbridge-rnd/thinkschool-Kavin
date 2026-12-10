using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// The routing helper used by the policy scheme. It must never throw, whatever it is given.
public sealed class UnvalidatedJwtReaderTests
{
    [Theory]
    [InlineData("Bearer abc", "abc")]
    [InlineData("bearer abc", "abc")]          // the scheme name is case-insensitive
    [InlineData("Bearer   abc  ", "abc")]
    [InlineData("Bearer ", null)]
    [InlineData("Bearer", null)]
    [InlineData("Basic abc", null)]
    [InlineData("", null)]
    public void GetBearerToken_ReadsOnlyBearerCredentials(string header, string? expected)
    {
        Assert.Equal(expected, UnvalidatedJwtReader.GetBearerToken(new StringValues(header)));
    }

    [Fact]
    public void GetBearerToken_WithNoHeader_ReturnsNull()
    {
        Assert.Null(UnvalidatedJwtReader.GetBearerToken(StringValues.Empty));
    }

    [Fact]
    public void GetBearerToken_WithTwoHeaders_JoinsThemLikeJwtBearerDoes()
    {
        // JwtBearer would see "a,Bearer b" and reject it; routing sees the same string.
        Assert.Equal("a,Bearer b", UnvalidatedJwtReader.GetBearerToken(new StringValues(["Bearer a", "Bearer b"])));
    }

    [Fact]
    public void TryReadIssuer_ReadsTheIssuerOfASignedToken()
    {
        var token = $"{B64("""{"alg":"RS256"}""")}.{B64("""{"iss":"https://issuer.example"}""")}.c2ln";

        Assert.True(UnvalidatedJwtReader.TryReadIssuer(token, out var issuer));
        Assert.Equal("https://issuer.example", issuer);
    }

    public static TheoryData<string> UnreadableTokens() => new()
    {
        "",
        "not-a-jwt",
        "a.b.c",
        "..",
        "....",
        $"{B64("""{"alg":"RS256"}""")}.!!!.sig",
        $"{B64("""{"alg":"RS256"}""")}.{B64("not json")}.sig",
        $"{B64("""{"alg":"RS256"}""")}.{B64("""{"iss":123}""")}.sig",
        $"{B64("""{"alg":"RS256"}""")}.{B64("""{"iss":["a","b"]}""")}.sig",
        $"{B64("""{"alg":"RS256"}""")}.{B64("[]")}.sig",
        $"{B64("""{"alg":"RS256"}""")}.{B64("{}")}.sig",
        $"{B64("not json")}.{B64("""{"iss":"x"}""")}.sig",
        $"{B64("""{"alg":"RSA-OAEP","enc":"A256GCM"}""")}.a.b.c.d",
        new string('A', 300_000) + ".b.c"
    };

    [Theory]
    [MemberData(nameof(UnreadableTokens))]
    public void TryReadIssuer_ReturnsFalseAndNeverThrows_ForUnreadableTokens(string token)
    {
        Assert.False(UnvalidatedJwtReader.TryReadIssuer(token, out var issuer));
        Assert.Null(issuer);
    }

    [Fact]
    public void TryReadIssuer_WellFormedEncryptedToken_ReturnsFalseAndNeverThrows()
    {
        // A real JWE (the five-part row above is malformed and fails earlier). Its
        // encrypted payload names the Entra issuer, but without the key the claims
        // cannot be read, so the token must never be routed by issuer.
        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://login.microsoftonline.com/0d1e2f3a-4b5c-4d6e-8f70-112233445566/v2.0",
            EncryptingCredentials = new EncryptingCredentials(
                key, SecurityAlgorithms.Aes256KW, SecurityAlgorithms.Aes128CbcHmacSha256)
        });
        Assert.True(handler.CanReadToken(token));
        Assert.True(new JsonWebToken(token).IsEncrypted);

        Assert.False(UnvalidatedJwtReader.TryReadIssuer(token, out var issuer));
        Assert.Null(issuer);
    }

    [Fact]
    public void TryReadIssuer_ReturnsFalse_ForNull()
    {
        Assert.False(UnvalidatedJwtReader.TryReadIssuer(null, out var issuer));
        Assert.Null(issuer);
    }

    private static string B64(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
}
