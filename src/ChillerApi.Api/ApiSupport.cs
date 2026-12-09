using System.Security.Claims;
using ChillerApi.Domain;
using ChillerApi.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Api;

public static class ApiSupport
{
    public static Guid Actor(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(TokenSettings.SubjectClaim)!);
    public static Guid Session(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(TokenSettings.SessionClaim)!);
    public static AuditContext Audit(this HttpContext http, TimeProvider time) =>
        new(http.User.Actor(), time.GetUtcNow(), http.TraceIdentifier);

    public static IResult Problem(HttpContext http, int status, string? detail = null) =>
        Results.Problem(statusCode: status, title: ReasonPhrases.GetReasonPhrase(status), detail: detail,
            extensions: new Dictionary<string, object?> { ["traceId"] = http.TraceIdentifier });

    public static async Task EnsureDeviceAsync(HttpContext http, ChillerDb db, string device, CancellationToken ct)
    {
        var actor = http.User.Actor();
        if (!await db.DeviceGrants.AnyAsync(g => g.AccountId == actor && g.DeviceId == device, ct))
            throw new RuleViolation("Device is outside the authenticated sender's scope.", 403);
    }

    public static async Task BindSimulationRunAsync(Guid runId, HttpContext http, ChillerDb db, CancellationToken ct)
    {
        var actor = http.User.Actor();
        var owner = await db.SimulationRuns.Where(r => r.Id == runId).Select(r => (Guid?)r.OwnerId).SingleOrDefaultAsync(ct);
        if (owner is null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT chiller.SimulationRuns (Id, OwnerId)
                SELECT {runId}, {actor} WHERE NOT EXISTS (
                    SELECT 1 FROM chiller.SimulationRuns WITH (UPDLOCK, HOLDLOCK) WHERE Id = {runId}
                );
                """, ct);
            owner = await db.SimulationRuns.Where(r => r.Id == runId).Select(r => r.OwnerId).SingleAsync(ct);
        }
        if (owner != actor)
            throw new RuleViolation("Simulation run is outside the authenticated sender's scope.", 403);
    }
}
