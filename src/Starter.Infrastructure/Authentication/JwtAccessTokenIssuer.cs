using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Starter.Application.Authentication;
using Starter.Domain.Users;

namespace Starter.Infrastructure.Authentication;

internal sealed class JwtAccessTokenIssuer(
    TokenKeys keys,
    IOptions<JwtOptions> jwtOptions,
    IOptions<AuthenticationOptions> authOptions,
    TimeProvider timeProvider) : IAccessTokenIssuer
{
    private readonly JsonWebTokenHandler _handler = new();

    public AccessToken Issue(User user)
    {
        var jwt = jwtOptions.Value;
        var now = timeProvider.GetUtcNow();
        var expires = now.Add(authOptions.Value.AccessTokenLifetime);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Name, user.DisplayName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim("role", user.Role.ToString()),
            ]),
            SigningCredentials = keys.SigningCredentials,
        };

        return new AccessToken(_handler.CreateToken(descriptor), expires);
    }
}
