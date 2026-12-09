namespace ChillerApi.Domain;

public enum AlertState { Open, Acknowledged, Resolved }
public enum OrderState { New, Assigned, InProgress, Completed, Rework, Approved, Cancelled }
public enum WorkAction { Assign, Start, Complete, Approve, Rework, Cancel }

public sealed class RuleViolation(string message, int status = 422) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class Alert
{
    public long Id { get; set; }
    public long PredictionId { get; set; }
    public long LatestPredictionId { get; set; }
    public required string DeviceId { get; set; }
    public int Source { get; set; }
    public Guid RunScope { get; set; }
    public required string FaultCode { get; set; }
    public AlertState State { get; set; }
    public int Version { get; set; } = 1;
    public int Occurrences { get; set; } = 1;
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }

    public void Review(AlertState next, string? reason)
    {
        if (State == AlertState.Resolved || next != State + 1)
            throw new RuleViolation("Invalid alert transition.", 409);
        if (next == AlertState.Resolved && string.IsNullOrWhiteSpace(reason))
            throw new RuleViolation("Resolution requires a reason.");
        State = next;
        Version++;
    }

    public void Repeat(long predictionId, DateTimeOffset now)
    {
        LatestPredictionId = predictionId;
        LastSeenAt = now;
        Occurrences++;
        Version++;
    }
}

public sealed class WorkOrder
{
    public long Id { get; set; }
    public required string DeviceId { get; set; }
    public long? AlertId { get; set; }
    public required string Summary { get; set; }
    public Guid? AssigneeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public OrderState State { get; set; }
    public int Version { get; set; } = 1;

    public void Apply(WorkAction action, Guid? assignee, string? reason, string? actions,
        bool? inspectionPassed, bool? faultVerified, DateTimeOffset now)
    {
        switch (action, State)
        {
            case (WorkAction.Assign, OrderState.New or OrderState.Assigned or OrderState.Rework):
                AssigneeId = assignee ?? throw new RuleViolation("Assignment requires a technician.");
                State = OrderState.Assigned;
                break;
            case (WorkAction.Start, OrderState.Assigned or OrderState.Rework):
                if (AssigneeId is null)
                    throw new RuleViolation("Assign the order before starting work.", 409);
                State = OrderState.InProgress;
                break;
            case (WorkAction.Complete, OrderState.InProgress):
                if (string.IsNullOrWhiteSpace(actions))
                    throw new RuleViolation("Completion requires a description of the work performed.");
                State = OrderState.Completed;
                break;
            case (WorkAction.Approve, OrderState.Completed):
                if (inspectionPassed != true || faultVerified is null || string.IsNullOrWhiteSpace(reason))
                    throw new RuleViolation("Approval requires a passed inspection, verification decision and notes.");
                State = OrderState.Approved;
                break;
            case (WorkAction.Rework, OrderState.Completed):
                if (inspectionPassed != false || string.IsNullOrWhiteSpace(reason))
                    throw new RuleViolation("Rework requires a failed inspection and notes.");
                State = OrderState.Rework;
                break;
            case (WorkAction.Cancel, OrderState.New or OrderState.Assigned or OrderState.InProgress or OrderState.Completed or OrderState.Rework):
                if (string.IsNullOrWhiteSpace(reason))
                    throw new RuleViolation("Cancellation requires a reason.");
                State = OrderState.Cancelled;
                break;
            default:
                throw new RuleViolation("Invalid work order transition.", 409);
        }

        UpdatedAt = now;
        Version++;
    }
}

public sealed class MaintenanceRecord
{
    public long Id { get; set; }
    public long WorkOrderId { get; set; }
    public Guid ActorId { get; set; }
    public WorkAction Action { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public string? Reason { get; set; }
    public string? Actions { get; set; }
    public string? Parts { get; set; }
    public string? Observations { get; set; }
    public bool? InspectionPassed { get; set; }
    public bool? FaultVerified { get; set; }
}
