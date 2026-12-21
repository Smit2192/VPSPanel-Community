using System.ComponentModel.DataAnnotations;

namespace VpsDeploymentPanel.Web.Models;

public enum ComponentTechnology { React, Node, Static, Php, AspNetCore, Docker, NextJs }
public enum DeploymentStrategy { Together, Independently, AspNetCoreHostedReact, ComponentRepositories }
public enum ProvisioningJobStatus { Queued, Running, Succeeded, Failed, Superseded }

public sealed class DeploymentProject
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool MonitoringOnly => string.IsNullOrEmpty(RepositoryUrl);
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool UsesComponentRepositories => Strategy == DeploymentStrategy.ComponentRepositories;
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(80)] public required string Name { get; set; }
    [MaxLength(80)] public string NameNormalized { get; set; } = string.Empty;
    [MaxLength(50)] public required string Key { get; set; }
    // Permanent key for host paths, services and accounts.
    [MaxLength(50)] public string? RuntimeKey { get; set; }
    [MaxLength(500)] public string? Description { get; set; }
    [MaxLength(253)] public required string Domain { get; set; }
    [MaxLength(253)] public string? ApiSubdomain { get; set; }
    [MaxLength(2048)] public required string RepositoryUrl { get; set; }
    [MaxLength(100)] public string Branch { get; set; } = "main";
    [MaxLength(30)] public string Environment { get; set; } = "Production";
    public bool SslEnabled { get; set; } = true;
    public DeploymentStrategy Strategy { get; set; }
    public int RollbackRetention { get; set; } = 5;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<DeploymentComponent> Components { get; set; } = [];
    public List<ProjectDomain> Domains { get; set; } = [];

    public IReadOnlyList<DeploymentComponent> ComponentsForDeployment() =>
        UsesComponentRepositories ? Components.OrderBy(component => component.Id).ToArray() : Components;

    public void Rename(string name, string key)
    {
        RuntimeKey ??= Key;
        Name = name;
        NameNormalized = name.ToUpperInvariant();
        Key = key;
    }
}

public sealed class DeploymentComponent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public DeploymentProject Project { get; set; } = null!;
    [MaxLength(80)] public required string Name { get; set; }
    public ComponentTechnology Technology { get; set; }
    [MaxLength(2048)] public string? RepositoryUrl { get; set; }
    [MaxLength(100)] public string? Branch { get; set; }
    [MaxLength(512)] public required string SourceDirectory { get; set; }
    [MaxLength(512)] public string? ProjectFile { get; set; }
    [MaxLength(30)] public string? PackageManager { get; set; }
    [MaxLength(30)] public string? PackageManagerVersion { get; set; }
    [MaxLength(2000)] public string? BuildCommand { get; set; }
    [MaxLength(2000)] public string? TestCommand { get; set; }
    [MaxLength(512)] public required string OutputDirectory { get; set; }
    [MaxLength(512)] public required string DeploymentDestination { get; set; }
    [MaxLength(512)] public string? Route { get; set; }
    [MaxLength(1000)] public string? HealthCheckUrl { get; set; }
    [MaxLength(100)] public string? ServiceName { get; set; }
    public int? Port { get; set; }
    public bool SpaFallback { get; set; }
    public List<NodePackage> NodePackages { get; set; } = [];
}

public sealed class NodePackage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ComponentId { get; set; }
    public DeploymentComponent Component { get; set; } = null!;
    [MaxLength(214)] public required string Name { get; set; }
    [MaxLength(100)] public required string Version { get; set; }
    public bool IsDevDependency { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProvisioningJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public DeploymentProject Project { get; set; } = null!;
    public ProvisioningJobStatus Status { get; set; } = ProvisioningJobStatus.Queued;
    [MaxLength(100)] public string Stage { get; set; } = "Queued";
    [MaxLength(4000)] public string? FailureDetails { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

