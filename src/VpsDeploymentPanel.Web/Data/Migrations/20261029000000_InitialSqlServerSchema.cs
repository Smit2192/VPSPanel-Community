using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261029000000_InitialSqlServerSchema")]
public sealed class InitialSqlServerSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE [dbo].[AspNetRoles] ([Id] nvarchar(450) NOT NULL CONSTRAINT [PK_AspNetRoles] PRIMARY KEY, [Name] nvarchar(256) NULL, [NormalizedName] nvarchar(256) NULL, [ConcurrencyStamp] nvarchar(max) NULL);
        CREATE TABLE [dbo].[AspNetUsers] ([Id] nvarchar(450) NOT NULL CONSTRAINT [PK_AspNetUsers] PRIMARY KEY, [UserName] nvarchar(256) NULL, [NormalizedUserName] nvarchar(256) NULL, [Email] nvarchar(256) NULL, [NormalizedEmail] nvarchar(256) NULL, [EmailConfirmed] bit NOT NULL, [PasswordHash] nvarchar(max) NULL, [SecurityStamp] nvarchar(max) NULL, [ConcurrencyStamp] nvarchar(max) NULL, [PhoneNumber] nvarchar(max) NULL, [PhoneNumberConfirmed] bit NOT NULL, [TwoFactorEnabled] bit NOT NULL, [LockoutEnd] datetimeoffset NULL, [LockoutEnabled] bit NOT NULL, [AccessFailedCount] int NOT NULL);
        CREATE TABLE [dbo].[AspNetRoleClaims] ([Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY, [RoleId] nvarchar(450) NOT NULL, [ClaimType] nvarchar(max) NULL, [ClaimValue] nvarchar(max) NULL, CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [dbo].[AspNetRoles] ([Id]) ON DELETE CASCADE);
        CREATE TABLE [dbo].[AspNetUserClaims] ([Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY, [UserId] nvarchar(450) NOT NULL, [ClaimType] nvarchar(max) NULL, [ClaimValue] nvarchar(max) NULL, CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [dbo].[AspNetUsers] ([Id]) ON DELETE CASCADE);
        CREATE TABLE [dbo].[AspNetUserLogins] ([LoginProvider] nvarchar(128) NOT NULL, [ProviderKey] nvarchar(128) NOT NULL, [ProviderDisplayName] nvarchar(max) NULL, [UserId] nvarchar(450) NOT NULL, CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]), CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [dbo].[AspNetUsers] ([Id]) ON DELETE CASCADE);
        CREATE TABLE [dbo].[AspNetUserRoles] ([UserId] nvarchar(450) NOT NULL, [RoleId] nvarchar(450) NOT NULL, CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]), CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [dbo].[AspNetUsers] ([Id]) ON DELETE CASCADE, CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [dbo].[AspNetRoles] ([Id]) ON DELETE CASCADE);
        CREATE TABLE [dbo].[AspNetUserTokens] ([UserId] nvarchar(450) NOT NULL, [LoginProvider] nvarchar(128) NOT NULL, [Name] nvarchar(128) NOT NULL, [Value] nvarchar(max) NULL, CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]), CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [dbo].[AspNetUsers] ([Id]) ON DELETE CASCADE);
        CREATE UNIQUE INDEX [RoleNameIndex] ON [dbo].[AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL;
        CREATE INDEX [EmailIndex] ON [dbo].[AspNetUsers] ([NormalizedEmail]);
        CREATE UNIQUE INDEX [UserNameIndex] ON [dbo].[AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL;
        CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [dbo].[AspNetRoleClaims] ([RoleId]);
        CREATE INDEX [IX_AspNetUserClaims_UserId] ON [dbo].[AspNetUserClaims] ([UserId]);
        CREATE INDEX [IX_AspNetUserLogins_UserId] ON [dbo].[AspNetUserLogins] ([UserId]);
        CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [dbo].[AspNetUserRoles] ([RoleId]);

        CREATE TABLE [dbo].[Projects] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Projects] PRIMARY KEY, [Name] nvarchar(80) NOT NULL, [NameNormalized] nvarchar(80) NOT NULL, [Key] nvarchar(50) NOT NULL, [Description] nvarchar(500) NULL, [Domain] nvarchar(253) NOT NULL, [ApiSubdomain] nvarchar(253) NULL, [RepositoryUrl] nvarchar(2048) NOT NULL, [Branch] nvarchar(100) NOT NULL, [Environment] nvarchar(30) NOT NULL, [SslEnabled] bit NOT NULL, [Strategy] nvarchar(max) NOT NULL, [RollbackRetention] int NOT NULL, [CreatedAt] datetimeoffset NOT NULL);
        CREATE UNIQUE INDEX [IX_Projects_NameNormalized] ON [dbo].[Projects] ([NameNormalized]);
        CREATE UNIQUE INDEX [IX_Projects_Key] ON [dbo].[Projects] ([Key]);
        CREATE UNIQUE INDEX [IX_Projects_Domain] ON [dbo].[Projects] ([Domain]);
        CREATE UNIQUE INDEX [IX_Projects_ApiSubdomain] ON [dbo].[Projects] ([ApiSubdomain]) WHERE [ApiSubdomain] IS NOT NULL;
        CREATE TABLE [dbo].[Components] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Components] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [Name] nvarchar(80) NOT NULL, [Technology] nvarchar(max) NOT NULL, [SourceDirectory] nvarchar(512) NOT NULL, [ProjectFile] nvarchar(512) NULL, [PackageManager] nvarchar(30) NULL, [PackageManagerVersion] nvarchar(30) NULL, [BuildCommand] nvarchar(2000) NULL, [TestCommand] nvarchar(2000) NULL, [OutputDirectory] nvarchar(512) NOT NULL, [DeploymentDestination] nvarchar(512) NOT NULL, [Route] nvarchar(512) NULL, [HealthCheckUrl] nvarchar(1000) NULL, [ServiceName] nvarchar(100) NULL, [Port] int NULL, [SpaFallback] bit NOT NULL, CONSTRAINT [FK_Components_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [dbo].[Projects] ([Id]) ON DELETE CASCADE);
        CREATE UNIQUE INDEX [IX_Components_Port] ON [dbo].[Components] ([Port]) WHERE [Port] IS NOT NULL;
        CREATE UNIQUE INDEX [IX_Components_ProjectId_Name] ON [dbo].[Components] ([ProjectId], [Name]);
        CREATE UNIQUE INDEX [IX_Components_ProjectId_DeploymentDestination] ON [dbo].[Components] ([ProjectId], [DeploymentDestination]);
        CREATE TABLE [dbo].[ProvisioningJobs] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_ProvisioningJobs] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [Status] nvarchar(max) NOT NULL, [Stage] nvarchar(100) NOT NULL, [FailureDetails] nvarchar(4000) NULL, [CreatedAt] datetimeoffset NOT NULL, [StartedAt] datetimeoffset NULL, [FinishedAt] datetimeoffset NULL, CONSTRAINT [FK_ProvisioningJobs_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [dbo].[Projects] ([Id]) ON DELETE CASCADE);
        CREATE INDEX [IX_ProvisioningJobs_ProjectId] ON [dbo].[ProvisioningJobs] ([ProjectId]);
        CREATE TABLE [dbo].[ProjectDomains] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_ProjectDomains] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [HostName] nvarchar(253) NOT NULL, [IsPrimary] bit NOT NULL, [DnsVerifiedAt] datetimeoffset NULL, CONSTRAINT [FK_ProjectDomains_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [dbo].[Projects] ([Id]) ON DELETE CASCADE);
        CREATE INDEX [IX_ProjectDomains_ProjectId] ON [dbo].[ProjectDomains] ([ProjectId]);
        CREATE UNIQUE INDEX [IX_ProjectDomains_HostName] ON [dbo].[ProjectDomains] ([HostName]);
        CREATE TABLE [dbo].[DeploymentConfigurations] ([ProjectId] uniqueidentifier NOT NULL CONSTRAINT [PK_DeploymentConfigurations] PRIMARY KEY, [FtpsHost] nvarchar(253) NOT NULL, [FtpsPort] int NOT NULL, [RemoteDirectory] nvarchar(512) NOT NULL, [HealthCheckTimeoutSeconds] int NOT NULL, [HealthCheckRetries] int NOT NULL, [MigrationStrategy] nvarchar(30) NOT NULL, CONSTRAINT [FK_DeploymentConfigurations_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [dbo].[Projects] ([Id]) ON DELETE CASCADE);
        CREATE TABLE [dbo].[DeploymentReleases] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_DeploymentReleases] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [ReleaseId] nvarchar(80) NOT NULL, [CommitSha] nvarchar(64) NOT NULL, [Status] nvarchar(30) NOT NULL, [IsActive] bit NOT NULL, [CreatedAt] datetimeoffset NOT NULL, [ActivatedAt] datetimeoffset NULL, [RolledBackAt] datetimeoffset NULL, [FailureDetails] nvarchar(4000) NULL, CONSTRAINT [FK_DeploymentReleases_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [dbo].[Projects] ([Id]) ON DELETE CASCADE);
        CREATE UNIQUE INDEX [IX_DeploymentReleases_ProjectId_ReleaseId] ON [dbo].[DeploymentReleases] ([ProjectId], [ReleaseId]);
        CREATE TABLE [dbo].[DeploymentHistory] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_DeploymentHistory] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [ReleaseId] uniqueidentifier NULL, [ProvisioningJobId] uniqueidentifier NULL, [Stage] nvarchar(80) NOT NULL, [Outcome] nvarchar(30) NOT NULL, [SafeDetails] nvarchar(4000) NULL, [OccurredAt] datetimeoffset NOT NULL);
        CREATE INDEX [IX_DeploymentHistory_ProjectId_OccurredAt] ON [dbo].[DeploymentHistory] ([ProjectId], [OccurredAt]);
        CREATE TABLE [dbo].[DeploymentCredentials] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_DeploymentCredentials] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [ComponentId] uniqueidentifier NULL, [Kind] nvarchar(30) NOT NULL, [KeyId] nvarchar(100) NOT NULL, [Ciphertext] varbinary(max) NOT NULL, [Nonce] varbinary(max) NOT NULL, [AuthenticationTag] varbinary(max) NOT NULL, [CreatedAt] datetimeoffset NOT NULL, [RotatedAt] datetimeoffset NULL);
        CREATE INDEX [IX_DeploymentCredentials_ProjectId_Kind] ON [dbo].[DeploymentCredentials] ([ProjectId], [Kind]);
        CREATE TABLE [dbo].[SslCertificates] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_SslCertificates] PRIMARY KEY, [ProjectId] uniqueidentifier NOT NULL, [ProjectDomainId] uniqueidentifier NOT NULL, [Status] nvarchar(30) NOT NULL, [IssuedAt] datetimeoffset NULL, [ExpiresAt] datetimeoffset NULL, [LastRenewalAttemptAt] datetimeoffset NULL, [LastSafeError] nvarchar(1000) NULL);
        CREATE UNIQUE INDEX [IX_SslCertificates_ProjectDomainId] ON [dbo].[SslCertificates] ([ProjectDomainId]);
        CREATE TABLE [dbo].[AuditLogs] ([Id] uniqueidentifier NOT NULL CONSTRAINT [PK_AuditLogs] PRIMARY KEY, [ActorUserId] nvarchar(450) NULL, [Action] nvarchar(100) NOT NULL, [EntityType] nvarchar(100) NOT NULL, [EntityId] nvarchar(100) NULL, [SafeDetails] nvarchar(4000) NULL, [OccurredAt] datetimeoffset NOT NULL);
        """
    );

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE [dbo].[AuditLogs];
        DROP TABLE [dbo].[SslCertificates];
        DROP TABLE [dbo].[DeploymentCredentials];
        DROP TABLE [dbo].[DeploymentHistory];
        DROP TABLE [dbo].[DeploymentReleases];
        DROP TABLE [dbo].[DeploymentConfigurations];
        DROP TABLE [dbo].[ProjectDomains];
        DROP TABLE [dbo].[ProvisioningJobs];
        DROP TABLE [dbo].[Components];
        DROP TABLE [dbo].[Projects];
        DROP TABLE [dbo].[AspNetUserTokens];
        DROP TABLE [dbo].[AspNetUserRoles];
        DROP TABLE [dbo].[AspNetUserLogins];
        DROP TABLE [dbo].[AspNetUserClaims];
        DROP TABLE [dbo].[AspNetRoleClaims];
        DROP TABLE [dbo].[AspNetRoles];
        DROP TABLE [dbo].[AspNetUsers];
        """
    );
}
