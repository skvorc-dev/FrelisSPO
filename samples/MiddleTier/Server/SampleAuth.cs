using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SpoExample.Module;

namespace SpoExample.MiddleTier.Server;

/// <summary>The application's own sign-in: a demo user store and HS256 JWTs. Not FrankenSPO's security; the middle tier only reads the validated user.</summary>
public static class SampleAuth
{
    /// <summary>The authorization policy of the <c>MarkPaid</c> action: the <c>staff</c> role.</summary>
    public const string StaffPolicy = "Staff";

    /// <summary>The issuer of the sample's tokens.</summary>
    public const string Issuer = "spo-sample-server";

    /// <summary>The audience of the sample's tokens.</summary>
    public const string Audience = "spo-sample-client";

    // A real application uses its own user store with salted, slow password hashes (for example Argon2id), never passwords in code.
    private static readonly Dictionary<string, (byte[] PasswordHash, string[] Roles)> Users = new(StringComparer.Ordinal)
    {
        ["alice"] = (Hash("alice-demo"), ["staff"]),
        ["bob"] = (Hash("bob-demo"), []),
    };

    private static readonly byte[] UnknownUserHash = Hash(Guid.NewGuid().ToString());

    /// <summary>Adds JWT bearer authentication and the <see cref="StaffPolicy"/>, and returns the signing key.</summary>
    /// <param name="builder">The application builder; its configuration holds <c>Jwt:Key</c>.</param>
    /// <returns>The signing key's bytes.</returns>
    /// <exception cref="InvalidOperationException"><c>Jwt:Key</c> is missing or shorter than 32 bytes in UTF-8.</exception>
    public static byte[] AddJwtSignIn(WebApplicationBuilder builder)
    {
        var key = builder.Configuration["Jwt:Key"] is { } text ? Encoding.UTF8.GetBytes(text) : [];
        if (key.Length < 32)
            throw new InvalidOperationException("The JWT signing key 'Jwt:Key' is missing or shorter than 32 bytes. Set it with "
                + "'dotnet user-secrets set \"Jwt:Key\" \"<at least 32 random characters>\" --project samples/MiddleTier/Server' in Development, "
                + "or the environment variable 'Jwt__Key' elsewhere.");

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = Issuer,
                ValidateAudience = true,
                ValidAudience = Audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                // Pin the algorithm: the token's own header never picks how it is verified (no "none", no other family).
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "sub",
                RoleClaimType = "role",
            };
        });
        builder.Services.AddAuthorization(a => a.AddPolicy(StaffPolicy, p => p.RequireRole("staff")));
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, SampleJson.Default));
        return key;
    }

    /// <summary>Maps <c>POST /auth/login</c>: a token for a known user and password, otherwise 401 without saying which part was wrong.</summary>
    /// <param name="app">The application.</param>
    /// <param name="key">The signing key <see cref="AddJwtSignIn"/> returned.</param>
    public static void MapLogin(WebApplication app, byte[] key)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256);
        app.MapPost("/auth/login", Results<Ok<LoginResponse>, UnauthorizedHttpResult, BadRequest> (LoginRequest request) =>
        {
            // Bound before hashing: a huge password must not cost the server a hash of its size.
            if ((request.User?.Length ?? 0) > MaxFieldLength || (request.Password?.Length ?? 0) > MaxFieldLength)
                return TypedResults.BadRequest();
            // Compare against a dummy hash for an unknown user too, so the timing does not tell whether the user exists.
            var name = request.User ?? "";
            var known = Users.TryGetValue(name, out var user);
            var matches = CryptographicOperations.FixedTimeEquals(Hash(request.Password ?? ""), known ? user.PasswordHash : UnknownUserHash);
            if (!known || !matches)
                return TypedResults.Unauthorized();
            var claims = new List<Claim> { new("sub", name) };
            claims.AddRange(user.Roles.Select(r => new Claim("role", r)));
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(claims),
                Issuer = Issuer,
                Audience = Audience,
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = credentials,
            });
            return TypedResults.Ok(new LoginResponse(token));
        }).AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(MaxLoginBodyBytes));
    }

    /// <summary>The longest user name and password the sign-in reads, in characters; a longer field is refused before it is hashed.</summary>
    public const int MaxFieldLength = 256;

    /// <summary>The largest sign-in body, in bytes.</summary>
    public const long MaxLoginBodyBytes = 4096;

    private static byte[] Hash(string password) => SHA256.HashData(Encoding.UTF8.GetBytes(password));
}
