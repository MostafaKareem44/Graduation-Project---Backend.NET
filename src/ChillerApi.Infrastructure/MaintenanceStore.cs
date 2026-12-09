using ChillerApi.Contracts;
using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed class MaintenanceStore(ChillerDb db)
{
    public async Task<Alert> ReviewAlertAsync(long id, AlertReview command, AlertState next, AuditContext audit, CancellationToken ct)
    {
        ValidateText(command.Reason, 1000);
        var alert = await db.Alerts.FindAsync([id], ct) ?? throw new RuleViolation("Alert was not found.", 404);
        CheckVersion(command.Version, alert.Version);
        ReviewAlert(alert, next, command.Reason, audit);
        await db.SaveChangesAsync(ct);
        return alert;
    }

    public async Task<WorkOrder> CreateAsync(NewWorkOrder command, AuditContext audit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.Summary) || command.Summary.Length > 250)
            throw new RuleViolation("Provide a summary of up to 250 characters.", 400);
        if (!await db.Chillers.AnyAsync(c => c.Id == command.DeviceId, ct))
            throw new RuleViolation("Device was not found.", 404);
        var alert = command.AlertId.HasValue ? await db.Alerts.FindAsync([command.AlertId.Value], ct) : null;
        if (command.AlertId.HasValue && (alert is null || alert.DeviceId != command.DeviceId))
            throw new RuleViolation("Matching alert was not found.", 404);
        if (alert?.State == AlertState.Resolved)
            throw new RuleViolation("Only active alerts can generate a work order.", 409);
        if (alert?.State == AlertState.Open)
            ReviewAlert(alert, AlertState.Acknowledged, "Work order created after review.", audit);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var order = new WorkOrder { AlertId = alert?.Id, DeviceId = command.DeviceId, Summary = command.Summary,
            CreatedAt = audit.At, UpdatedAt = audit.At };
        db.WorkOrders.Add(order);
        await db.SaveChangesAsync(ct);
        db.AuditLogs.Add(audit.Entry("work-order.create", order.Id.ToString(), result: order.State.ToString()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return order;
    }

    public IQueryable<WorkOrder> Orders(Guid actor, bool canReview, ReadingScope? scope = null)
    {
        var query = db.WorkOrders.AsNoTracking().Where(o => canReview || o.AssigneeId == actor);
        if (scope is null) return query;
        return query.Where(o => (o.AlertId == null && scope.Source == DataSource.Live) ||
            db.Alerts.Any(a => a.Id == o.AlertId && a.Source == (int)scope.Source && a.RunScope == scope.RunScope));
    }

    public async Task<WorkOrder> UpdateAsync(long id, WorkAction action, WorkUpdate command,
        bool canReview, AuditContext audit, CancellationToken ct)
    {
        var technicianAction = action is WorkAction.Start or WorkAction.Complete;
        if (!technicianAction && !canReview)
            throw new RuleViolation("This transition requires a maintenance reviewer.", 403);
        var order = await db.WorkOrders.SingleOrDefaultAsync(o => o.Id == id && (canReview || o.AssigneeId == audit.ActorId), ct)
            ?? throw new RuleViolation("Work order was not found.", 404);
        ValidateText(command.Reason, 1000);
        ValidateText(command.Actions, 2000);
        ValidateText(command.Parts, 1000);
        ValidateText(command.Observations, 2000);
        CheckVersion(command.Version, order.Version);
        if (action == WorkAction.Assign && !await db.AccountRoles.AnyAsync(a => a.AccountId == command.AssigneeId && a.Role == "Technician", ct))
            throw new RuleViolation("Assignment requires an active technician.");
        if (action != WorkAction.Assign && command.AssigneeId.HasValue ||
            action is not (WorkAction.Approve or WorkAction.Rework) && (command.InspectionPassed.HasValue || command.FaultVerified.HasValue) ||
            action == WorkAction.Rework && command.FaultVerified == true ||
            action != WorkAction.Complete && (command.Actions is not null || command.Parts is not null ||
                                              command.Observations is not null))
            throw new RuleViolation("Work record fields do not match the requested transition.", 400);

        var prior = order.State;
        var oldAssignee = order.AssigneeId;
        order.Apply(action, command.AssigneeId, command.Reason, command.Actions, command.InspectionPassed, command.FaultVerified, audit.At);
        db.MaintenanceRecords.Add(new MaintenanceRecord { WorkOrderId = id, ActorId = audit.ActorId!.Value,
            Action = action, RecordedAt = audit.At, Reason = command.Reason, Actions = command.Actions, Parts = command.Parts,
            Observations = command.Observations, InspectionPassed = command.InspectionPassed, FaultVerified = command.FaultVerified });
        db.AuditLogs.Add(audit.Entry("work-order." + action.ToString().ToLowerInvariant(), id.ToString(),
            $"{prior} assignee={oldAssignee}", $"{order.State} assignee={order.AssigneeId}", command.Reason));
        if (action == WorkAction.Approve && order.AlertId is { } alertId)
        {
            var alert = await db.Alerts.SingleAsync(a => a.Id == alertId, ct);
            if (command.FaultVerified == true)
                await CreateVerifiedFaultAsync(order, alert, audit, ct);
            if (alert.State == AlertState.Acknowledged)
                ReviewAlert(alert, AlertState.Resolved, command.Reason, audit);
        }
        await db.SaveChangesAsync(ct);
        return order;
    }

    private async Task CreateVerifiedFaultAsync(WorkOrder order, Alert alert, AuditContext audit, CancellationToken ct)
    {
        if (!await db.FaultTypes.AnyAsync(t => t.Code == alert.FaultCode, ct))
            db.FaultTypes.Add(new FaultType { Code = alert.FaultCode });

        db.FaultEvents.Add(new FaultEvent { DeviceId = order.DeviceId, FaultCode = alert.FaultCode,
            Source = alert.Source, RunScope = alert.RunScope, ExternalId = "work-order-" + order.Id,
            StartedAt = audit.At, Verification = alert.Source == (int)DataSource.Live
                ? "EngineerVerifiedField" : "EngineerReviewedSimulation" });
    }

    private void ReviewAlert(Alert alert, AlertState next, string? reason, AuditContext audit)
    {
        var prior = alert.State;
        alert.Review(next, reason);
        db.AlertHistory.Add(new AlertHistory { AlertId = alert.Id, ActorId = audit.ActorId,
            PriorState = prior, ResultingState = next, Reason = reason, At = audit.At });
        db.AuditLogs.Add(audit.Entry("alert.review", alert.Id.ToString(), prior.ToString(), next.ToString(), reason));
        db.OutboxMessages.Add(new OutboxMessage { Kind = "alert.updated", DeviceId = alert.DeviceId,
            Source = alert.Source, RunScope = alert.RunScope, EntityId = alert.Id, CreatedAt = audit.At });
    }

    private static void CheckVersion(int supplied, int current)
    {
        if (supplied != current)
            throw new RuleViolation("The resource changed. Read it again and retry with the current version.", 409);
    }

    private static void ValidateText(string? field, int max)
    {
        if (field?.Length > max)
            throw new RuleViolation($"Text may contain at most {max} characters.", 400);
    }
}
