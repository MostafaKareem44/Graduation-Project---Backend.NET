using ChillerApi.Application;
using ChillerApi.Contracts;
using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed class EquipmentStore(ChillerDb db)
{
    public IQueryable<ChillerView> Query() => db.Chillers.AsNoTracking().Select(c =>
        new ChillerView(c.Id, c.Name, c.Location.Name, c.Model.Name, c.Model.RatedCapacityTr, c.AllowsLive));

    public async Task<ChillerView> SaveAsync(ChillerInput input, string? updateId, AuditContext audit, CancellationToken ct)
    {
        if (!TelemetryRules.ValidDeviceId(input.Id) || !Valid(input.Name, 120) || !Valid(input.Location, 120) ||
            !Valid(input.Model, 180) || input.RatedCapacityTr is <= 0 or > 9999999 || (updateId is not null && updateId != input.Id))
            throw new RuleViolation("Provide a valid matching device ID, name, location, model and rated capacity.", 400);

        var existing = await db.Chillers.FindAsync([input.Id], ct);
        if (updateId is null && existing is not null)
            throw new RuleViolation("Device already exists.", 409);
        if (updateId is not null && existing is null)
            throw new RuleViolation("Device was not found.", 404);

        var prior = existing?.Name;
        var location = await db.Locations.SingleOrDefaultAsync(x => x.Name == input.Location, ct) ?? new Location { Name = input.Location };
        var model = await db.ChillerModels.SingleOrDefaultAsync(x => x.Name == input.Model && x.RatedCapacityTr == input.RatedCapacityTr, ct)
            ?? new ChillerModel { Name = input.Model, RatedCapacityTr = input.RatedCapacityTr };
        var chiller = existing ?? new Chiller { Id = input.Id, Name = input.Name, Location = location, Model = model };
        chiller.Name = input.Name;
        chiller.Location = location;
        chiller.Model = model;
        chiller.AllowsLive = input.AllowsLive;
        if (existing is null) db.Chillers.Add(chiller);
        db.AuditLogs.Add(audit.Entry(existing is null ? "chiller.create" : "chiller.update", input.Id, prior, input.Name));
        await db.SaveChangesAsync(ct);
        return new(input.Id, input.Name, location.Name, model.Name, model.RatedCapacityTr, chiller.AllowsLive);
    }

    private static bool Valid(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max &&
        value == value.Trim();
}
