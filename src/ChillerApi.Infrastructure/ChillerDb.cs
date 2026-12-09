using System.Text.Json;
using ChillerApi.Application;
using ChillerApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ChillerApi.Infrastructure;

public sealed class ChillerDb(DbContextOptions<ChillerDb> options) : DbContext(options)
{
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<ChillerModel> ChillerModels => Set<ChillerModel>();
    public DbSet<Chiller> Chillers => Set<Chiller>();
    public DbSet<SensorDefinition> SensorDefinitions => Set<SensorDefinition>();
    public DbSet<SensorReading> SensorReadings => Set<SensorReading>();
    public DbSet<HistoricalDevice> HistoricalDevices => Set<HistoricalDevice>();
    public DbSet<SimulationRun> SimulationRuns => Set<SimulationRun>();
    public DbSet<FaultType> FaultTypes => Set<FaultType>();
    public DbSet<FaultEvent> FaultEvents => Set<FaultEvent>();
    public DbSet<TrainingAnnotation> TrainingAnnotations => Set<TrainingAnnotation>();
    public DbSet<ModelVersion> ModelVersions => Set<ModelVersion>();
    public DbSet<PredictionJob> PredictionJobs => Set<PredictionJob>();
    public DbSet<Prediction> Predictions => Set<Prediction>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AlertHistory> AlertHistory => Set<AlertHistory>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<MaintenanceRecord> MaintenanceRecords => Set<MaintenanceRecord>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountRole> AccountRoles => Set<AccountRole>();
    public DbSet<DeviceGrant> DeviceGrants => Set<DeviceGrant>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<AuditEntry> AuditLogs => Set<AuditEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("chiller");
        model.Entity<Location>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasIndex(x => x.Name).IsUnique();
        });
        model.Entity<ChillerModel>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(180);
            e.Property(x => x.RatedCapacityTr).HasPrecision(12, 3);
            e.HasIndex(x => new { x.Name, x.RatedCapacityTr }).IsUnique();
        });
        model.Entity<Chiller>(e =>
        {
            e.Property(x => x.Id).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasOne(x => x.Location).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Model).WithMany().OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SensorDefinition>(e =>
        {
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Unit).HasMaxLength(16);
            e.HasData(SensorFeatures.All.Select(x => new SensorDefinition { Name = x.Key, Unit = x.Value.Unit }));
        });
        model.Entity<SensorReading>(e =>
        {
            Link<Chiller>(e, nameof(SensorReading.DeviceId));
            e.Property(x => x.PayloadHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            e.Property(x => x.CorrelationId).HasMaxLength(64).IsUnicode(false);
            e.Property(x => x.QuarantineReason).HasMaxLength(160);
            e.Property(x => x.ActualCapacityTr).HasPrecision(15, 6);
            e.Property(x => x.ThermalCop).HasPrecision(15, 6);
            e.Property(x => x.ChilledDeltaTC).HasPrecision(15, 6);
            e.HasIndex(x => new { x.Source, x.RunScope, x.DeviceId, x.ObservedAt }).IsUnique();
            e.HasIndex(x => new { x.Source, x.RunScope, x.DeviceId, x.ReceivedAt });
            e.HasIndex(x => new { x.Source, x.RunScope, x.ObservedAt }).IncludeProperties(x => new
            {
                x.DeviceId, x.ActualCapacityTr, x.ThermalCop, x.ChilledDeltaTC, x.QuarantineReason
            });
        });
        model.Entity<HistoricalDevice>(e =>
        {
            e.HasKey(x => new { x.RunScope, x.DeviceId });
            e.Property(x => x.ReportedModel).HasMaxLength(180);
            e.Property(x => x.RatedCapacityTr).HasPrecision(12, 3);
            Link<Chiller>(e, nameof(HistoricalDevice.DeviceId));
        });
        model.Entity<SimulationRun>(e => Link<Account>(e, nameof(SimulationRun.OwnerId)));
        model.Entity<FaultType>(e =>
        {
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(120);
        });
        model.Entity<FaultEvent>(e =>
        {
            Link<Chiller>(e, nameof(FaultEvent.DeviceId));
            Link<FaultType>(e, nameof(FaultEvent.FaultCode));
            e.Property(x => x.ExternalId).HasMaxLength(100);
            e.Property(x => x.Verification).HasMaxLength(40);
            e.HasIndex(x => new { x.Source, x.RunScope, x.DeviceId, x.ExternalId }).IsUnique();
            e.HasIndex(x => new { x.Source, x.RunScope, x.StartedAt });
        });
        model.Entity<TrainingAnnotation>(e =>
        {
            e.HasKey(x => x.ReadingId);
            Link<SensorReading>(e, nameof(TrainingAnnotation.ReadingId));
            Link<FaultEvent>(e, nameof(TrainingAnnotation.FaultEventId));
            e.Property(x => x.DegradationLevel).HasPrecision(20, 8);
        });
        model.Entity<ModelVersion>(e =>
        {
            e.Property(x => x.Id).HasMaxLength(48);
            e.HasIndex(x => x.Active).HasFilter("[Active] = 1").IsUnique();
            e.HasData(new ModelVersion
            {
                Id = "demo-v1", ManifestJson = JsonSerializer.Serialize(ModelManifest.Demo, DataJson.Options),
                RegisteredAt = DateTimeOffset.UnixEpoch
            }, new ModelVersion { Id = "unavailable", ManifestJson = "{}", RegisteredAt = DateTimeOffset.UnixEpoch });
        });
        model.Entity<PredictionJob>(e =>
        {
            e.HasOne(x => x.Reading).WithMany().HasForeignKey(x => x.ReadingId).OnDelete(DeleteBehavior.Restrict);
            Link<ModelVersion>(e, nameof(PredictionJob.ModelVersionId));
            e.Property(x => x.LastError).HasMaxLength(160);
            e.HasIndex(x => new { x.ReadingId, x.ModelVersionId }).IsUnique();
            e.HasIndex(x => x.ReadingId).HasFilter("[OriginalIngestionJob] = 1").IsUnique();
            e.HasIndex(x => new { x.State, x.AvailableAt });
            e.HasIndex(x => new { x.State, x.LeaseUntil });
        });
        model.Entity<Prediction>(e =>
        {
            Link<PredictionJob>(e, nameof(Prediction.JobId));
            Link<SensorReading>(e, nameof(Prediction.ReadingId));
            Link<ModelVersion>(e, nameof(Prediction.ModelVersionId));
            Link<Chiller>(e, nameof(Prediction.DeviceId));
            e.Property(x => x.Score).HasPrecision(9, 8);
            e.Property(x => x.Probability).HasPrecision(9, 8);
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.Property(x => x.FaultCode).HasMaxLength(80);
            e.HasIndex(x => x.JobId).IsUnique();
            e.HasIndex(x => new { x.Source, x.RunScope, x.DeviceId, x.AnchorAt, x.Id });
        });
        model.Entity<Alert>(e =>
        {
            Link<Prediction>(e, nameof(Alert.PredictionId));
            Link<Prediction>(e, nameof(Alert.LatestPredictionId));
            Link<Chiller>(e, nameof(Alert.DeviceId));
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.FaultCode).HasMaxLength(80);
            e.HasIndex(x => new { x.Source, x.RunScope, x.DeviceId, x.FaultCode })
                .HasFilter("[State] < 2").IsUnique();
            e.HasIndex(x => new { x.Source, x.RunScope, x.OpenedAt });
        });
        model.Entity<AlertHistory>(e =>
        {
            Link<Alert>(e, nameof(Infrastructure.AlertHistory.AlertId));
            Link<Account>(e, nameof(Infrastructure.AlertHistory.ActorId));
            e.Property(x => x.Reason).HasMaxLength(1000);
        });
        model.Entity<WorkOrder>(e =>
        {
            Link<Chiller>(e, nameof(WorkOrder.DeviceId));
            Link<Alert>(e, nameof(WorkOrder.AlertId));
            Link<Account>(e, nameof(WorkOrder.AssigneeId));
            e.Property(x => x.Summary).HasMaxLength(250);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.AlertId).IsUnique().HasFilter("[AlertId] IS NOT NULL");
            e.HasIndex(x => new { x.AssigneeId, x.Id });
        });
        model.Entity<MaintenanceRecord>(e =>
        {
            Link<WorkOrder>(e, nameof(MaintenanceRecord.WorkOrderId));
            Link<Account>(e, nameof(MaintenanceRecord.ActorId));
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.Actions).HasMaxLength(2000);
            e.Property(x => x.Parts).HasMaxLength(1000);
            e.Property(x => x.Observations).HasMaxLength(2000);
        });
        model.Entity<Account>(e =>
        {
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.NormalizedUsername).HasMaxLength(64);
            e.HasIndex(x => x.NormalizedUsername).IsUnique();
            e.Property(x => x.PasswordHash).HasMaxLength(300);
        });
        model.Entity<AccountRole>(e =>
        {
            e.HasKey(x => new { x.AccountId, x.Role });
            e.Property(x => x.Role).HasMaxLength(16);
            e.HasOne<Account>().WithMany(x => x.Roles).HasForeignKey(x => x.AccountId);
        });
        model.Entity<DeviceGrant>(e =>
        {
            e.HasKey(x => new { x.AccountId, x.DeviceId });
            e.HasOne<Account>().WithMany(x => x.Grants).HasForeignKey(x => x.AccountId);
            Link<Chiller>(e, nameof(DeviceGrant.DeviceId));
        });
        model.Entity<AuthSession>(e =>
        {
            Link<Account>(e, nameof(AuthSession.AccountId));
            e.Property(x => x.RefreshHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            e.HasIndex(x => x.RefreshHash).IsUnique();
        });
        model.Entity<AuditEntry>(e =>
        {
            Link<Account>(e, nameof(AuditEntry.ActorId));
            e.Property(x => x.Action).HasMaxLength(60);
            e.Property(x => x.Entity).HasMaxLength(100);
            e.Property(x => x.Previous).HasMaxLength(500);
            e.Property(x => x.Result).HasMaxLength(500);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.CorrelationId).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => x.At);
        });
        model.Entity<OutboxMessage>(e =>
        {
            Link<Chiller>(e, nameof(OutboxMessage.DeviceId));
            e.Property(x => x.Kind).HasMaxLength(48);
            e.HasIndex(x => new { x.PublishedAt, x.Id });
        });
    }

    private static void Link<TPrincipal>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder entity, string foreignKey)
        where TPrincipal : class => entity.HasOne(typeof(TPrincipal)).WithMany().HasForeignKey(foreignKey).OnDelete(DeleteBehavior.Restrict);
}

public sealed class HistoricalDevice
{
    public Guid RunScope { get; set; }
    public required string DeviceId { get; set; }
    public required string ReportedModel { get; set; }
    public decimal RatedCapacityTr { get; set; }
}

public sealed class SimulationRun
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
}

public sealed class FaultType
{
    public required string Code { get; set; }
}

public sealed class FaultEvent
{
    public long Id { get; set; }
    public required string DeviceId { get; set; }
    public required string FaultCode { get; set; }
    public required string ExternalId { get; set; }
    public int Source { get; set; }
    public Guid RunScope { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public required string Verification { get; set; }
    public string? MetadataJson { get; set; }
}

public sealed class TrainingAnnotation
{
    public long ReadingId { get; set; }
    public long FaultEventId { get; set; }
    public int AnomalyLabel { get; set; }
    public decimal? DegradationLevel { get; set; }
}

public sealed class AlertHistory
{
    public long Id { get; set; }
    public long AlertId { get; set; }
    public Guid? ActorId { get; set; }
    public AlertState? PriorState { get; set; }
    public AlertState ResultingState { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class Account
{
    public Guid Id { get; set; }
    public required string Username { get; set; }
    public required string NormalizedUsername { get; set; }
    public string PasswordHash { get; set; } = "";
    public List<AccountRole> Roles { get; set; } = [];
    public List<DeviceGrant> Grants { get; set; } = [];
}

public sealed class AccountRole
{
    public Guid AccountId { get; set; }
    public required string Role { get; set; }
}

public sealed class DeviceGrant
{
    public Guid AccountId { get; set; }
    public required string DeviceId { get; set; }
}

public sealed class AuthSession
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public required string RefreshHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed record AuditContext(Guid? ActorId, DateTimeOffset At, string CorrelationId)
{
    public AuditEntry Entry(string action, string entity, string? previous = null, string? result = null, string? reason = null) =>
        new() { ActorId = ActorId, At = At, CorrelationId = CorrelationId, Action = action, Entity = entity,
            Previous = previous, Result = result, Reason = reason };
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public Guid? ActorId { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Action { get; set; }
    public required string Entity { get; set; }
    public string? Previous { get; set; }
    public string? Result { get; set; }
    public string? Reason { get; set; }
    public required string CorrelationId { get; set; }
}

public sealed class OutboxMessage
{
    public long Id { get; set; }
    public required string Kind { get; set; }
    public required string DeviceId { get; set; }
    public int Source { get; set; }
    public Guid RunScope { get; set; }
    public long EntityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
}
