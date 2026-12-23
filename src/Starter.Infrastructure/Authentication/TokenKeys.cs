using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Starter.Infrastructure.Authentication;

/// <summary>
/// The key pair for access tokens. The private key creates tokens and never leaves the API. The public
/// key can only check them, so it is safe to hand out. With one shared key, every service that checks
/// tokens could also create them.
/// </summary>
public sealed class TokenKeys : IDisposable
{
    private const string Algorithm = SecurityAlgorithms.EcdsaSha256;

    private readonly ECDsa _privateKey;
    private readonly ECDsa _publicKey;

    public TokenKeys(IOptions<JwtOptions> options)
    {
        _privateKey = Read(options.Value.PrivateKey);
        _publicKey = ECDsa.Create(_privateKey.ExportParameters(includePrivateParameters: false));

        // Tokens name the key that signed them. The name is a hash of the public key, so a new key gets a
        // new name without anyone having to choose one.
        var publicKey = new ECDsaSecurityKey(_publicKey);
        var id = Base64UrlEncoder.Encode(publicKey.ComputeJwkThumbprint());
        publicKey.KeyId = id;

        // This remembers objects that use the keys. The default one belongs to the whole process, and would hand them
        // out even after the keys were disposed. Tests notice that, because they run several copies in one process.
        var cryptography = new CryptoProviderFactory();
        publicKey.CryptoProviderFactory = cryptography;

        ValidationKey = publicKey;
        SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(_privateKey) { KeyId = id, CryptoProviderFactory = cryptography }, Algorithm);
        PublicKeySet = CreateKeySet(id, _publicKey.ExportParameters(includePrivateParameters: false).Q);
    }

    internal SigningCredentials SigningCredentials { get; }

    public SecurityKey ValidationKey { get; }

    /// <summary>The public key in the standard format for sharing it (JSON Web Key Set, RFC 7517).</summary>
    public object PublicKeySet { get; }

    public static bool IsValid(string? privateKey)
    {
        try
        {
            using var key = Read(privateKey ?? string.Empty);
            return key.KeySize == 256;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _privateKey.Dispose();
        _publicKey.Dispose();
    }

    private static ECDsa Read(string privateKey)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKey), out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static object CreateKeySet(string id, ECPoint point) => new
    {
        keys = new[]
        {
            new { kty = "EC", use = "sig", alg = Algorithm, crv = "P-256", kid = id, x = Base64UrlEncoder.Encode(point.X), y = Base64UrlEncoder.Encode(point.Y) },
        },
    };
}
