using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext(options)
{
    public DbSet<DeploymentProject> Projects => Set<DeploymentProject>();
    public DbSet<DeploymentComponent> Components => Set<DeploymentComponent>();
    public DbSet<ProvisioningJob> ProvisioningJobs => Set<ProvisioningJob>();
    public DbSet<ProjectDomain> ProjectDomains => Set<ProjectDomain>();
    public DbSet<DeploymentConfiguration> DeploymentConfigurations => Set<DeploymentConfiguration>();
    public DbSet<DeploymentRelease> DeploymentReleases => Set<DeploymentRelease>();
    public DbSet<DeploymentHistory> DeploymentHistory => Set<DeploymentHistory>();
    public DbSet<DeploymentCredential> DeploymentCredentials => Set<DeploymentCredential>();
    public DbSet<SslCertificateRecord> SslCertificates => Set<SslCertificateRecord>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemMetricSnapshot> SystemMetricSnapshots => Set<SystemMetricSnapshot>();
    public DbSet<ProjectMetricSnapshot> ProjectMetricSnapshots => Set<ProjectMetricSnapshot>();
    public DbSet<ProjectHealthCheck> ProjectHealthChecks => Set<ProjectHealthCheck>();
    public DbSet<MonitoringConfiguration> MonitoringConfigurations => Set<MonitoringConfiguration>();
    public DbSet<MonitoringAlert> MonitoringAlerts => Set<MonitoringAlert>();
    public DbSet<MonitoringAlertEvent> MonitoringAlertEvents => Set<MonitoringAlertEvent>();
    public DbSet<ProjectServiceStatus> ProjectServiceStatuses => Set<ProjectServiceStatus>();
    public DbSet<MonitoringAuditLog> MonitoringAuditLogs => Set<MonitoringAuditLog>();
    public DbSet<NodePackage> NodePackages => Set<NodePackage>();

    public DbSet<EmailAlertConfiguration> EmailAlertConfigurations => Set<EmailAlertConfiguration>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<SystemMetricSnapshot>().HasIndex(x => x.CollectedAt);
        builder.Entity<ProjectMetricSnapshot>().HasIndex(x => new { x.ProjectId, x.CollectedAt });
        builder.Entity<ProjectMetricSnapshot>().HasOne<DeploymentComponent>().WithMany().HasForeignKey(x => x.ComponentId).OnDelete(DeleteBehavior.NoAction);
        builder.Entity<ProjectHealthCheck>().HasIndex(x => new { x.ProjectId, x.CheckedAt });
        builder.Entity<ProjectHealthCheck>().HasOne<DeploymentComponent>().WithMany().HasForeignKey(x => x.ComponentId).OnDelete(DeleteBehavior.NoAction);
        builder.Entity<MonitoringConfiguration>().Property(x => x.Id).UseIdentityColumn();
        builder.Entity<MonitoringAlert>().HasIndex(x => x.AlertKey).IsUnique().HasFilter("[Status] = N'Active'");
        builder.Entity<MonitoringAlert>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<MonitoringAlertEvent>().HasIndex(x => new { x.AlertId, x.OccurredAt });
        builder.Entity<MonitoringAlertEvent>().HasOne(x => x.Alert).WithMany().HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<ProjectServiceStatus>().HasIndex(x => new { x.ProjectId, x.CheckedAt });
        builder.Entity<ProjectServiceStatus>().HasOne<DeploymentComponent>().WithMany().HasForeignKey(x => x.ComponentId).OnDelete(DeleteBehavior.NoAction);
        builder.Entity<MonitoringAuditLog>().HasOne<DeploymentProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
        builder.Entity<MonitoringAuditLog>().HasIndex(x => x.OccurredAt);
        builder.Entity<DeploymentProject>().HasIndex(x => x.Key).IsUnique();
        builder.Entity<DeploymentProject>().HasIndex(x => x.NameNormalized).IsUnique();
        builder.Entity<DeploymentProject>().HasIndex(x => x.Domain).IsUnique();
        builder.Entity<DeploymentProject>().HasIndex(x => x.ApiSubdomain).IsUnique();
        builder.Entity<ProjectMetricSnapshot>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<ProjectHealthCheck>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<ProjectServiceStatus>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<DeploymentProject>().HasMany(x => x.Components).WithOne(x => x.Project).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<DeploymentComponent>().HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();
        builder.Entity<DeploymentComponent>().HasIndex(x => new { x.ProjectId, x.DeploymentDestination }).IsUnique();
        builder.Entity<NodePackage>().HasIndex(x => new { x.ComponentId, x.Name }).IsUnique();
        builder.Entity<NodePackage>().HasOne(x => x.Component).WithMany(x => x.NodePackages).HasForeignKey(x => x.ComponentId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<DeploymentComponent>().HasIndex(x => x.Port).IsUnique().HasFilter("[Port] IS NOT NULL");
        builder.Entity<ProvisioningJob>().HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<ProjectDomain>().HasIndex(x => x.HostName).IsUnique();
        builder.Entity<ProjectDomain>().HasOne(x => x.Project).WithMany(x => x.Domains).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<DeploymentProject>().HasIndex(x => x.RuntimeKey).IsUnique().HasFilter("[RuntimeKey] IS NOT NULL");
        builder.Entity<DeploymentConfiguration>().HasKey(x => x.ProjectId);
        builder.Entity<DeploymentConfiguration>().HasOne(x => x.Project).WithOne().HasForeignKey<DeploymentConfiguration>(x => x.ProjectId);
        builder.Entity<DeploymentRelease>().HasIndex(x => new { x.ProjectId, x.ReleaseId }).IsUnique();
        builder.Entity<DeploymentHistory>().HasIndex(x => new { x.ProjectId, x.OccurredAt });
        builder.Entity<DeploymentCredential>().HasIndex(x => new { x.ProjectId, x.Kind });
        builder.Entity<SslCertificateRecord>().HasIndex(x => x.ProjectDomainId).IsUnique();
        builder.Entity<DeploymentProject>().Property(x => x.Strategy).HasConversion<string>();
        builder.Entity<DeploymentComponent>().Property(x => x.Technology).HasConversion<string>();
        builder.Entity<ProvisioningJob>().Property(x => x.Status).HasConversion<string>();
    }
}


