using System.ComponentModel.DataAnnotations;

namespace Starter.Infrastructure.Authentication;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required]
    public string Issuer { get; set; } = null!;

    [Required]
    public string Audience { get; set; } = null!;

    /// <summary>
    /// An ES256 private key (EC P-256, PKCS#8, base64 on one line). Supplied through user secrets or
    /// environment variables. scripts/new-env creates one.
    /// </summary>
    [Required]
    public string PrivateKey { get; set; } = null!;
}
