using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace ChillerApi.Api;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Engineer = "Engineer";
    public const string Technician = "Technician";
    public const string Viewer = "Viewer";
    public const string Collector = "Collector";
    public const string Simulator = "Simulator";
    public static readonly string[] Staff = [Admin, Manager, Engineer, Technician, Viewer];
    public static readonly string[] Reviewers = [Admin, Manager, Engineer];
    public static readonly string[] Submitters = [Collector, Simulator];
    public static readonly string[] Work = [.. Reviewers, Technician];
    public static bool Reviews(ClaimsPrincipal user) => Reviewers.Any(user.IsInRole);
}

public sealed record TokenSettings(string Issuer, string Audience, SymmetricSecurityKey Key)
{
    public const string SessionClaim = "sid";
    public const string SubjectClaim = "sub";
    public const string RoleClaim = "role";

    public static TokenSettings From(IConfiguration config)
    {
        var signingKey = config["Auth:SigningKeyBase64"];
        byte[] key;
        try { key = Convert.FromBase64String(signingKey ?? ""); }
        catch (FormatException) { throw new InvalidOperationException("Auth:SigningKeyBase64 must be Base64."); }
        if (key.Length < 32)
            throw new InvalidOperationException("Set Auth:SigningKeyBase64 to at least 32 bytes of random key material.");
        return new(config["Auth:Issuer"] ?? "ChillerApi", config["Auth:Audience"] ?? "ChillerDashboards", new(key));
    }

    public TokenValidationParameters Validation() => new()
    {
        ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = Key,
        ValidateAudience = true, ValidateIssuer = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
        RequireExpirationTime = true, RequireSignedTokens = true, ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.Zero, NameClaimType = SubjectClaim, RoleClaimType = RoleClaim
    };
}

public sealed class IdentityService(ChillerDb db, TokenSettings settings, IPasswordHasher<Account> passwords, TimeProvider clock)
{
    // This account is never persisted and gives nonexistent usernames the same password verification cost.
    private static readonly Account Dummy = BuildDummy();

    public async Task<Tokens> LoginAsync(LoginRequest request, string trace, CancellationToken ct)
    {
        if (request.Username is not { Length: > 0 and <= 64 } || request.Password is not { Length: > 0 and <= 128 })
            throw new RuleViolation("Invalid credentials.", 401);
        var account = await db.Accounts.Include(a => a.Roles).SingleOrDefaultAsync(
            a => a.NormalizedUsername == request.Username.ToUpperInvariant(), ct);
        var verify = account ?? Dummy;
        var outcome = passwords.VerifyHashedPassword(verify, verify.PasswordHash, request.Password);
        if (account is null || outcome == PasswordVerificationResult.Failed)
            throw new RuleViolation("Invalid credentials.", 401);

        if (outcome == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = passwords.HashPassword(account, request.Password);
        return await OpenSessionAsync(account, trace, "auth.login", ct);
    }

    public async Task<Tokens> RefreshAsync(RefreshRequest request, string trace, CancellationToken ct)
    {
        if (request.RefreshToken is not { Length: 64 })
            throw new RuleViolation("Invalid refresh token.", 401);
        var key = Digest(request.RefreshToken);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var current = await db.AuthSessions.AsNoTracking().SingleOrDefaultAsync(a => a.RefreshHash == key, ct);
        if (current is null)
            throw new RuleViolation("Invalid refresh token.", 401);
        var rotated = await db.AuthSessions.Where(a => a.Id == current.Id && a.RevokedAt == null && a.ExpiresAt > now)
            .ExecuteUpdateAsync(v => v.SetProperty(a => a.RevokedAt, now), ct);
        if (rotated != 1)
            throw new RuleViolation("Invalid refresh token.", 401);

        var account = await db.Accounts.Include(a => a.Roles).SingleAsync(a => a.Id == current.AccountId, ct);
        var tokens = await OpenSessionAsync(account, trace, "auth.refresh", ct);
        await transaction.CommitAsync(ct);
        return tokens;
    }

    public async Task LogoutAsync(Guid actor, Guid session, string trace, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.AuthSessions.Where(a => a.Id == session && a.AccountId == actor && a.RevokedAt == null)
            .ExecuteUpdateAsync(v => v.SetProperty(a => a.RevokedAt, now), ct);
        db.AuditLogs.Add(new AuditContext(actor, now, trace).Entry("auth.logout", actor.ToString()));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<Guid> CreateAsync(NewUser request, AuditContext audit, CancellationToken ct)
    {
        if (request.Username is not { Length: >= 3 and <= 64 } || request.Username.Any(
            c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
            request.Password is not { Length: >= 14 and <= 128 })
            throw new RuleViolation("Provide a valid username and a password of 14 to 128 characters.", 400);

        var account = new Account { Id = Guid.NewGuid(), Username = request.Username,
            NormalizedUsername = request.Username.ToUpperInvariant() };
        await SetAccessAsync(account, request.Roles, request.Devices, ct);
        account.PasswordHash = passwords.HashPassword(account, request.Password);
        db.Accounts.Add(account);
        db.AuditLogs.Add(audit.Entry("account.create", account.Id.ToString(), result: AccessDescription(account)));
        await db.SaveChangesAsync(ct);
        return account.Id;
    }

    public async Task ChangeRolesAsync(Guid id, UpdateRoles request, AuditContext audit, CancellationToken ct)
    {
        if (id == audit.ActorId)
            throw new RuleViolation("A separate administrator must change this account's own access.", 409);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await db.Accounts.Include(a => a.Roles).Include(a => a.Grants).AsSplitQuery()
            .SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new RuleViolation("User was not found.", 404);
        var previous = AccessDescription(account);
        await SetAccessAsync(account, request.Roles, request.Devices, ct);
        var sessionQuery = db.AuthSessions.Where(a => a.AccountId == id && a.RevokedAt == null);
        await sessionQuery.ExecuteUpdateAsync(v => v.SetProperty(a => a.RevokedAt, audit.At), ct);
        db.AuditLogs.Add(audit.Entry("account.access", id.ToString(), previous, AccessDescription(account)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task SetAccessAsync(Account account, string[]? roles, string[]? devices, CancellationToken ct)
    {
        var grants = devices ?? [];
        if (roles is null || roles.Length > Roles.Staff.Length || roles.Any(r => !Roles.Staff.Contains(r) && !Roles.Submitters.Contains(r)) ||
            roles.Distinct().Count() != roles.Length || grants.Length > 12 || grants.Any(d => !TelemetryRules.ValidDeviceId(d)) ||
            grants.Distinct().Count() != grants.Length)
            throw new RuleViolation("Invalid roles or device grants.", 400);

        var machine = roles.Any(Roles.Submitters.Contains);
        if (machine ? roles.Length != 1 || grants.Length == 0 : grants.Length != 0)
            throw new RuleViolation("A collector or simulator requires its own role and one to twelve grants.", 400);

        if (grants.Length > 0 && await db.Chillers.CountAsync(d => grants.Contains(d.Id), ct) != grants.Length)
            throw new RuleViolation("Device grants require registered devices.", 400);

        account.Roles.RemoveAll(r => !roles.Contains(r.Role));
        account.Roles.AddRange(roles.Except(account.Roles.Select(x => x.Role)).Select(r => new AccountRole { AccountId = account.Id, Role = r }).ToArray());
        account.Grants.RemoveAll(d => !grants.Contains(d.DeviceId));
        account.Grants.AddRange(grants.Except(account.Grants.Select(x => x.DeviceId)).Select(d => new DeviceGrant { AccountId = account.Id, DeviceId = d }).ToArray());
    }

    private async Task<Tokens> OpenSessionAsync(Account account, string trace, string operation, CancellationToken ct)
    {
        if (account.Roles.Count == 0)
            throw new RuleViolation("Invalid credentials.", 401);
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(15);
        var refresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var session = new AuthSession { Id = Guid.NewGuid(), AccountId = account.Id, RefreshHash = Digest(refresh),
            ExpiresAt = now.AddHours(12) };
        db.AuthSessions.Add(session);
        db.AuditLogs.Add(new AuditContext(account.Id, now, trace).Entry(operation, account.Id.ToString()));
        await db.SaveChangesAsync(ct);

        var claims = new List<Claim> { new(TokenSettings.SubjectClaim, account.Id.ToString()),
            new(TokenSettings.SessionClaim, session.Id.ToString()) };
        claims.AddRange(account.Roles.Select(r => new Claim(TokenSettings.RoleClaim, r.Role)));
        var jwt = new JwtSecurityToken(settings.Issuer, settings.Audience, claims, now.UtcDateTime, expires.UtcDateTime,
            new SigningCredentials(settings.Key, SecurityAlgorithms.HmacSha256));
        return new(new JwtSecurityTokenHandler().WriteToken(jwt), refresh, expires, account.Id);
    }

    private static string AccessDescription(Account a) => string.Join(',', a.Roles.Select(r => r.Role)) +
        " devices=" + string.Join(',', a.Grants.Select(d => d.DeviceId));

    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static Account BuildDummy()
    {
        var dummy = new Account { Username = "dummy", NormalizedUsername = "DUMMY" };
        dummy.PasswordHash = new PasswordHasher<Account>().HashPassword(dummy, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        return dummy;
    }
}
