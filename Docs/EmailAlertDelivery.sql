BEGIN TRANSACTION;
CREATE TABLE [EmailAlertConfigurations] (
    [Id] int NOT NULL IDENTITY,
    [Enabled] bit NOT NULL,
    [Host] nvarchar(253) NOT NULL,
    [Port] int NOT NULL,
    [UseStartTls] bit NOT NULL,
    [Username] nvarchar(320) NULL,
    [ProtectedPassword] nvarchar(max) NULL,
    [FromAddress] nvarchar(320) NOT NULL,
    [Recipients] nvarchar(2000) NOT NULL,
    [CriticalOnly] bit NOT NULL,
    [SendRecovery] bit NOT NULL,
    [LastProcessedEventId] bigint NOT NULL,
    [LastSentAt] datetimeoffset NULL,
    [LastAttemptAt] datetimeoffset NULL,
    [LastError] nvarchar(500) NULL,
    CONSTRAINT [PK_EmailAlertConfigurations] PRIMARY KEY ([Id])
);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261031010816_EmailAlertDelivery', N'10.0.9');

COMMIT;
GO

