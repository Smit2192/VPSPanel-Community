using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Models;

public sealed class ProjectDomain
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public DeploymentProject Project { get; set; } = null!;
    [MaxLength(253)] public required string HostName { get; set; }
    public bool IsPrimary { get; set; }
    public bool SslEnabled { get; set; } = true;
    public bool RedirectToPrimary { get; set; }
    public bool RedirectHttpToHttps { get; set; } = true;
    public DateTimeOffset? DnsVerifiedAt { get; set; }
    [MaxLength(30)] public string HealthStatus { get; set; } = "Unchecked";
    public DateTimeOffset? LastHealthCheckAt { get; set; }
    public int? LastHttpStatusCode { get; set; }
}

public sealed class DeploymentConfiguration
{
    public Guid ProjectId { get; set; }
    public DeploymentProject Project { get; set; } = null!;
    [MaxLength(253)] public required string FtpsHost { get; set; }
    public int FtpsPort { get; set; } = 21;
    [MaxLength(512)] public required string RemoteDirectory { get; set; }
    public int HealthCheckTimeoutSeconds { get; set; } = 30;
    public int HealthCheckRetries { get; set; } = 5;
    [MaxLength(30)] public string MigrationStrategy { get; set; } = "None";
}

public sealed class DeploymentRelease
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public DeploymentProject Project { get; set; } = null!;
    public Guid? ComponentId { get; set; }
    [MaxLength(80)] public required string ReleaseId { get; set; }
    [MaxLength(64)] public required string CommitSha { get; set; }
    [MaxLength(30)] public string Status { get; set; } = "Prepared";
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? RolledBackAt { get; set; }
    [MaxLength(4000)] public string? FailureDetails { get; set; }
}

public sealed class DeploymentHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid? ReleaseId { get; set; }
    public Guid? ProvisioningJobId { get; set; }
    [MaxLength(80)] public required string Stage { get; set; }
    [MaxLength(30)] public required string Outcome { get; set; }
    [MaxLength(4000)] public string? SafeDetails { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

// Store authenticated ciphertext and its nonce/tag only; encryption keys belong in an external key manager.
public sealed class DeploymentCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid? ComponentId { get; set; }
    [MaxLength(30)] public required string Kind { get; set; }
    [MaxLength(100)] public required string KeyId { get; set; }
    public required byte[] Ciphertext { get; set; }
    public required byte[] Nonce { get; set; }
    public required byte[] AuthenticationTag { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RotatedAt { get; set; }
}

public sealed class SslCertificateRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public Guid ProjectDomainId { get; set; }
    [MaxLength(30)] public required string Status { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastRenewalAttemptAt { get; set; }
    [MaxLength(1000)] public string? LastSafeError { get; set; }
}

public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(450)] public string? ActorUserId { get; set; }
    [MaxLength(100)] public required string Action { get; set; }
    [MaxLength(100)] public required string EntityType { get; set; }
    [MaxLength(100)] public string? EntityId { get; set; }
    [MaxLength(4000)] public string? SafeDetails { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
