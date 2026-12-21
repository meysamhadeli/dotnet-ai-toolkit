| Field | Value |
| --- | --- |
| name | authentication |
| description | Authentication for ASP.NET Core .NET 10+ APIs: JWT bearer validation parameters, JWKS key rotation, issuing short-lived tokens, refresh token rotation and reuse detection, cookie and OpenID Connect sessions, multiple schemes, token handling security, and tests with signed test tokens. Use when securing an API with tokens from an identity provider. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.AspNetCore.Authentication.JwtBearer, Microsoft.AspNetCore.Authentication.OpenIdConnect (optional), Microsoft.AspNetCore.TestHost (tests) |
| source | Microsoft Learn ASP.NET Core 10 docs; OWASP guidance; Mukesh Murugan; Duende; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | verified |

# Authentication

## Overview

Authentication answers "who is calling". ASP.NET Core models it as schemes, each backed by a handler that turns a request into a `ClaimsPrincipal`. Authorization then decides what that principal may do; see [authorization](authorization.md).

Pick the scheme by client type:

- JWT bearer for APIs called by services, mobile apps, and SPAs that hold a token. The API only validates tokens issued elsewhere.
- Cookie for server-rendered sites and for the backend-for-frontend (BFF) pattern, where the browser never sees a token.
- OpenID Connect (OIDC) to sign users in through an external provider, usually combined with a cookie session.

Boundaries: an API validates tokens, it does not store passwords or mint tokens unless it is the identity service. Delegate sign-in to a provider (Entra ID, Keycloak, Duende IdentityServer, Auth0) whenever possible.

Version notes for .NET 10: JWT bearer validates through `JsonWebTokenHandler` by default. Known API endpoints using cookie authentication now return 401 or 403 instead of redirecting to a login page. Set `MapInboundClaims = false` so claim names stay as issued (`sub`, `role`) instead of being remapped to long legacy URIs.

## Quick Reference

| Concern | Pattern | Notes |
| --- | --- | --- |
| API tokens | `AddJwtBearer` with `Authority` and `Audience` | Keys discovered from provider metadata (JWKS) |
| Validation | Issuer, audience, lifetime, signature, algorithm | Never disable; restrict `ValidAlgorithms` |
| Key rotation | Metadata address, no static key | Handler refreshes keys on unknown `kid` |
| Claims | `MapInboundClaims = false` | Use `sub`, `role`, `scope` as issued |
| Issuing tokens | Short access token (5 to 15 minutes), asymmetric key | Only in the identity service |
| Refresh | Opaque random token, stored hashed, rotated on use | Revoke the whole family on reuse |
| Browser app | Cookie or BFF, `HttpOnly`, `Secure`, `SameSite` | Do not keep tokens in `localStorage` |
| Sign-in | `AddOpenIdConnect` with authorization code and PKCE | Secrets from configuration |
| Mixed clients | Policy scheme with `ForwardDefaultSelector` | Pick bearer or cookie per request |
| Pipeline | `UseAuthentication` before `UseAuthorization` | Both before endpoints and the rate limiter |

## Structure

```
src/Orders.Api/
├── Common/
│   └── Security/
│       ├── AuthOptions.cs
│       └── AuthenticationExtensions.cs   // AddApiAuthentication
└── Program.cs
src/Identity.Api/                          // only if this service issues tokens
├── Tokens/
│   ├── TokenService.cs                    // access token creation
│   ├── RefreshTokenService.cs             // rotation and reuse detection
│   └── RefreshToken.cs
tests/Orders.Api.Tests/
└── AuthenticationTests.cs
```

## Template: JWT Bearer Validation

```csharp
// Common/Security/AuthOptions.cs
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    [Required, Url] public required string Authority { get; init; }
    [Required] public required string Audience { get; init; }
    public bool RequireHttpsMetadata { get; init; } = true;
}

// Common/Security/AuthenticationExtensions.cs
public static class AuthenticationExtensions
{
    public static IServiceCollection AddApiAuthentication(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<AuthOptions>()
            .Bind(config.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var auth = config.GetSection(AuthOptions.SectionName).Get<AuthOptions>()!;

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = auth.Authority;
                options.Audience = auth.Audience;
                options.RequireHttpsMetadata = auth.RequireHttpsMetadata;
                options.MapInboundClaims = false;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256],
                    NameClaimType = "sub",
                    RoleClaimType = "role",
                };

                options.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = context =>
                    {
                        // Log the reason server side; never echo exception details to the client.
                        context.HttpContext.RequestServices
                            .GetRequiredService<ILoggerFactory>()
                            .CreateLogger("Authentication")
                            .LogWarning("JWT rejected: {Error}", context.Exception.GetType().Name);
                        return Task.CompletedTask;
                    },
                };
            });

        services.AddAuthorization();
        return services;
    }
}
```

Program pipeline:

```csharp
builder.Services.AddApiAuthentication(builder.Configuration);
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();    // 401/403 bodies become problem details
app.UseAuthentication();     // sets HttpContext.User
app.UseAuthorization();
```

What each setting protects against:

- Issuer and audience stop a token minted for another service or tenant from being accepted here.
- Lifetime with a small `ClockSkew` limits replay of stolen tokens. The default skew is five minutes, which is far larger than needed.
- `ValidAlgorithms` blocks algorithm confusion attacks, including `none` and an RSA public key being used as an HMAC secret.
- `RequireHttpsMetadata` keeps metadata and JWKS retrieval off plain HTTP. Disable only for a local identity provider in development.
- `Authority` points at the provider. The handler downloads the OpenID configuration and the JSON Web Key Set (JWKS) and caches them.

If a token arrives with a header format other than `Authorization: Bearer`, such as a SignalR query string, extract it in `OnMessageReceived`. A custom scheme name does not change the expected header.

## Key Rotation

Use `Authority` or `MetadataAddress` and never paste a signing key into configuration. The provider publishes current and upcoming keys in its JWKS. The handler refreshes its cache periodically and also refreshes when a token arrives with an unknown `kid`, so rotation needs no redeploy. Keep the refresh enabled (it is by default) and let the refresh interval limits stop abusive tokens from forcing endless metadata calls.

If you do own the signing keys in the identity service, publish a JWKS endpoint with at least the current and previous public keys, include `kid` in every token header, and retire the old key only after the longest-lived token signed by it has expired.

## Template: Issuing Access Tokens (identity service only)

```csharp
public sealed class TokenService(IOptions<TokenOptions> options, TimeProvider clock)
{
    private readonly JsonWebTokenHandler _handler = new();

    public string CreateAccessToken(Guid userId, string email, IEnumerable<string> roles)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var claims = new List<Claim>
        {
            new("sub", userId.ToString()),
            new("email", email),
            new("jti", Guid.NewGuid().ToString("N")),
        };
        claims.AddRange(roles.Select(r => new Claim("role", r)));

        return _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now,
            IssuedAt = now,
            Expires = now.AddMinutes(10),
            SigningCredentials = settings.SigningCredentials, // RSA or ECDSA key with a KeyId
        });
    }
}
```

Use an asymmetric key so resource services need only the public key. Keep access tokens short and put only identifiers and coarse roles in them. JWT payloads are signed, not encrypted, so never place secrets or personal data inside.

## Template: Refresh Token Rotation

Refresh tokens are long lived, so treat them as passwords. Make them opaque random values, store only a hash, rotate on every use, and when an already-used token is presented revoke the whole family because it was likely stolen.

```csharp
public sealed class RefreshToken
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public Guid FamilyId { get; init; }
    public required string TokenHash { get; init; }
    public DateTime ExpiresAt { get; init; }
    public DateTime? UsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public sealed class RefreshTokenService(IdentityDbContext db, TokenService tokens, TimeProvider clock)
{
    public async Task<(string AccessToken, string RefreshToken)?> RotateAsync(string presented, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == Hash(presented), ct);

        if (existing is null || existing.ExpiresAt <= now || existing.RevokedAt is not null)
        {
            return null;
        }

        if (existing.UsedAt is not null)
        {
            // Reuse of a rotated token means theft or replay: kill the whole family.
            await db.RefreshTokens
                .Where(t => t.FamilyId == existing.FamilyId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            return null;
        }

        existing.UsedAt = now;

        var (raw, hash) = Generate();
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = existing.UserId,
            FamilyId = existing.FamilyId,
            TokenHash = hash,
            ExpiresAt = now.AddDays(14),
        });
        await db.SaveChangesAsync(ct);

        var user = await db.Users.SingleAsync(u => u.Id == existing.UserId, ct);
        return (tokens.CreateAccessToken(user.Id, user.Email, user.Roles), raw);
    }

    private static (string Raw, string Hash) Generate()
    {
        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        return (raw, Hash(raw));
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
```

Deliver refresh tokens to browsers in an `HttpOnly`, `Secure`, `SameSite` cookie scoped to the refresh path, and to native apps in secure OS storage. Revoke all of a user's families on password change and logout everywhere.

## Template: Cookie Sessions and OIDC

For a server-hosted web app or a BFF, keep tokens on the server and give the browser only an encrypted session cookie.

```csharp
builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = "__Host-booking";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = builder.Configuration["Oidc:Authority"];
        options.ClientId = builder.Configuration["Oidc:ClientId"];
        options.ClientSecret = builder.Configuration["Oidc:ClientSecret"]; // user-secrets or vault
        options.ResponseType = OpenIdConnectResponseType.Code;             // authorization code with PKCE
        options.UsePkce = true;
        options.SaveTokens = true;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.MapInboundClaims = false;
        options.Scope.Add("openid");
        options.Scope.Add("profile");
    });
```

State changing cookie authenticated endpoints need antiforgery protection, since browsers attach cookies automatically. `SameSite=Lax` blocks most cross-site posts but is not a substitute for antiforgery tokens on sensitive actions.

## Template: Mixed Schemes

When one API serves both browsers (cookie) and services (bearer), choose the scheme per request with a policy scheme.

```csharp
builder.Services.AddAuthentication("smart")
    .AddPolicyScheme("smart", "Cookie or bearer", options =>
    {
        options.ForwardDefaultSelector = context =>
            context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? JwtBearerDefaults.AuthenticationScheme
                : CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddJwtBearer()
    .AddCookie();
```

## Token Handling Security

- Prefer short access tokens, refresh rotation, and server-side revocation lists for the rare "log out now" cases. A JWT cannot be revoked by itself until it expires.
- Do not keep tokens in `localStorage` or `sessionStorage`. Any XSS reads them. Use `HttpOnly` cookies or a BFF.
- Serve everything over HTTPS and enable HSTS. Mark cookies `Secure`.
- Never log tokens, `Authorization` headers, or refresh tokens. Redact them in request logging.
- Keep client secrets and signing keys in user-secrets, environment variables, or a vault. See [configuration](configuration.md).
- Validate `scope` or `roles` claims in policies, not in endpoint code. See [authorization](authorization.md).
- Rate limit login and refresh endpoints. See [rate-limiting](rate-limiting.md).
- OWASP guidance to follow: use strong asymmetric algorithms, reject unsigned tokens, verify `iss`, `aud`, `exp`, and keep payloads minimal.

## Testing

Sign test tokens with a throwaway RSA key and swap the signing configuration in the test host. Validation stays on, so the tests prove rejection paths too.

```csharp
public sealed class AuthenticationTests : IAsyncLifetime
{
    private const string Issuer = "https://issuer.test";
    private const string Audience = "orders-api";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test-key" };
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = Issuer,
            ["Auth:Audience"] = Audience,
        });

        builder.Services.AddApiAuthentication(builder.Configuration);
        builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(_key);
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        });

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGet("/me", (ClaimsPrincipal user) => user.FindFirstValue("sub")).RequireAuthorization();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private string Token(string audience = Audience, TimeSpan? lifetime = null, SecurityKey? key = null)
    {
        var now = DateTime.UtcNow;
        var expires = now.Add(lifetime ?? TimeSpan.FromMinutes(5));

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new Claim("sub", "user-1")]),
            NotBefore = expires < now ? expires.AddMinutes(-10) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256),
        });
    }

    private Task<HttpResponseMessage> GetAsync(string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/me");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    [Fact]
    public async Task Valid_token_is_accepted_and_claims_keep_their_names()
    {
        var response = await GetAsync(Token());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("user-1", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Missing_token_returns_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(null)).StatusCode);

    [Fact]
    public async Task Expired_token_returns_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(Token(lifetime: TimeSpan.FromMinutes(-5)))).StatusCode);

    [Fact]
    public async Task Wrong_audience_returns_401() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(Token(audience: "other-api"))).StatusCode);

    [Fact]
    public async Task Token_signed_with_another_key_returns_401()
    {
        var foreign = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" };

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(Token(key: foreign))).StatusCode);
    }
}
```

For the service-wide variant, see [integration-testing](../../dotnet-testing/references/integration-testing.md).

## Critical Rules

1. Validate issuer, audience, lifetime, and signature on every token. Disabling any one lets forged or foreign tokens in.
2. Restrict `ValidAlgorithms` to the algorithms you use. This blocks algorithm confusion.
3. Discover signing keys from provider metadata. Static keys in config block rotation and invite leaks.
4. Keep `ClockSkew` at 30 seconds or less. Default five minutes extends token life without reason.
5. Set `MapInboundClaims = false` and read `sub` and `role` as issued so policies are predictable.
6. Keep access tokens short, rotate refresh tokens on every use, store only their hash, and revoke the family on reuse.
7. Never store tokens in browser storage readable by JavaScript. Use `HttpOnly` secure cookies or a BFF.
8. Keep secrets and keys out of source control. Use user-secrets, environment variables, or a vault.
9. Call `UseAuthentication` before `UseAuthorization` and before the rate limiter. Identity must exist first.
10. Never log or return tokens, exception details, or key material.

## Anti-Patterns to Avoid

```csharp
// ❌ WRONG: Issuer, audience, and lifetime checks turned off
options.TokenValidationParameters.ValidateIssuer = false;
options.TokenValidationParameters.ValidateAudience = false;
options.TokenValidationParameters.ValidateLifetime = false;

// ✅ CORRECT: Validate everything the token claims
options.TokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
};

// ❌ WRONG: Signing key committed in code
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("super-secret-signing-key"));

// ✅ CORRECT: Keys discovered from provider metadata, so rotation is free
options.Authority = builder.Configuration["Auth:Authority"];

// ❌ WRONG: Authorization before authentication
app.UseAuthorization();
app.UseAuthentication();

// ✅ CORRECT: Authenticate first, then authorize
app.UseAuthentication();
app.UseAuthorization();

// ❌ WRONG: Five minute default clock skew left in place
options.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(5);

// ✅ CORRECT: Tight skew for short-lived tokens
options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);

// ❌ WRONG: Refresh token stored in plain text and reusable forever
db.RefreshTokens.Add(new RefreshToken { Token = raw, ExpiresAt = now.AddYears(1) });

// ✅ CORRECT: Hashed, expiring, rotated, with family revocation on reuse
db.RefreshTokens.Add(new RefreshToken { TokenHash = Hash(raw), FamilyId = familyId, ExpiresAt = now.AddDays(14) });

// ❌ WRONG: Legacy claim remapping leaves "sub" under a long URI
var id = user.FindFirstValue(ClaimTypes.NameIdentifier); // null when MapInboundClaims is false

// ✅ CORRECT: Map nothing and read the claim as issued
options.MapInboundClaims = false;
var id = user.FindFirstValue("sub");

// ❌ WRONG: Token stored where scripts can read it
localStorage.setItem("access_token", token);

// ✅ CORRECT: HttpOnly secure cookie set by the server or BFF
options.Cookie.HttpOnly = true;
options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

// ❌ WRONG: Exception details returned to the caller
OnAuthenticationFailed = ctx => ctx.Response.WriteAsync(ctx.Exception.ToString());

// ✅ CORRECT: Log server side, return a bare 401
OnAuthenticationFailed = ctx => { logger.LogWarning("JWT rejected: {Type}", ctx.Exception.GetType().Name); return Task.CompletedTask; };
```

---

## Agent Gotchas

1. Agents build a `SymmetricSecurityKey` from a string in `appsettings.json` and call it done. Use the provider `Authority` for APIs.
2. Agents leave `MapInboundClaims` at its default, then read `sub` and get `null`, or write policies against remapped URIs.
3. Agents add `UseAuthorization()` without `UseAuthentication()`, or put them after `MapControllers`, producing 401 on everything.
4. Agents disable `ValidateAudience` to "make the token work" instead of fixing the audience mismatch.
5. Agents store refresh tokens in plain text and never rotate them.
6. Agents recommend `localStorage` for tokens in a SPA. Recommend a BFF or `HttpOnly` cookies.
7. Agents set `RequireHttpsMetadata = false` globally. It belongs in a development override only.
8. Agents put roles, emails, or permissions snapshots in tokens that live for hours, so changes do not take effect. Keep tokens short and fetch volatile permissions server side.

## Prerequisites

- .NET 10+ SDK, `Microsoft.AspNetCore.Authentication.JwtBearer`
- An identity provider that publishes OpenID Connect metadata and JWKS
- HTTPS everywhere, with certificates managed by the platform
- Secret storage such as user-secrets locally and a vault in production

## Knowledge Sources

This skill paraphrases the following. It does not copy their text.

- Microsoft Learn, "Configure JWT bearer authentication in ASP.NET Core" and "Use cookie authentication without ASP.NET Core Identity" (ASP.NET Core 10 docs)
- OWASP JSON Web Token and Authentication cheat sheets (cheatsheetseries.owasp.org)
- Mukesh Murugan, "Refresh Tokens in ASP.NET Core - A Complete .NET 10 Guide" (codewithmukesh.com)
- DigitallyElevated, "JWT access + refresh tokens in ASP.NET Core (.NET 10): rotation, revocation and the bugs to avoid" (dev.to), hashed tokens and family revocation
- Duende docs on BFF and cookie sessions (docs.duendesoftware.com)

## Related Skills

- [authorization](authorization.md) - Policies after authentication
- [configuration](configuration.md) - Authority, audience, and secret settings
- [problem-details](problem-details.md) - Error body for 401 and 403
- [rate-limiting](rate-limiting.md) - Throttling login and refresh endpoints
- [rest-http-client](rest-http-client.md) - Forwarding tokens on outbound calls
- [integration-testing](../../dotnet-testing/references/integration-testing.md) - Hosting the API in tests

## References

- [Authentication in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/)
- [Configure JWT bearer authentication](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-jwt-bearer-authentication)
- [Cookie authentication](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/cookie)
- [OpenID Connect in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/social/)
- [OWASP JWT cheat sheet](https://cheatsheetseries.owasp.org/cheatsheets/JSON_Web_Token_for_Java_Cheat_Sheet.html)
