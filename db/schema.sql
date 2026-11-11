IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [ConfigurationHistory] (
        [Id] bigint NOT NULL IDENTITY,
        [EntityType] nvarchar(50) NOT NULL,
        [EntityKey] nvarchar(100) NOT NULL,
        [ChangedAtUtc] datetime2 NOT NULL,
        [ChangedBy] nvarchar(100) NOT NULL,
        [Summary] nvarchar(500) NOT NULL,
        CONSTRAINT [PK_ConfigurationHistory] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [Destinations] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(100) NOT NULL,
        [BaseUrl] nvarchar(500) NOT NULL,
        [IsActive] bit NOT NULL,
        [TimeoutMs] int NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        [ConcurrencyToken] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_Destinations] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [EncryptionProfiles] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(100) NOT NULL,
        [KeyReference] nvarchar(100) NOT NULL,
        [Algorithm] nvarchar(30) NOT NULL,
        [IsActive] bit NOT NULL,
        CONSTRAINT [PK_EncryptionProfiles] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [RequestLogs] (
        [Id] uniqueidentifier NOT NULL,
        [CorrelationId] nvarchar(64) NOT NULL,
        [OperationKey] nvarchar(100) NOT NULL,
        [DestinationId] int NULL,
        [StartedAtUtc] datetime2 NOT NULL,
        [CompletedAtUtc] datetime2 NOT NULL,
        [DurationMs] int NOT NULL,
        [Forwarded] bit NOT NULL,
        [UpstreamStatusCode] int NULL,
        [ProxyStatusCode] int NOT NULL,
        [Outcome] nvarchar(30) NOT NULL,
        [Reason] nvarchar(100) NOT NULL,
        CONSTRAINT [PK_RequestLogs] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [Operations] (
        [Id] int NOT NULL IDENTITY,
        [Key] nvarchar(100) NOT NULL,
        [DestinationId] int NOT NULL,
        [Method] nvarchar(10) NOT NULL,
        [PathTemplate] nvarchar(500) NOT NULL,
        [IsActive] bit NOT NULL,
        [MaxRequestBytes] int NOT NULL,
        [MaxResponseBytes] int NOT NULL,
        [AllowUnknownParameters] bit NOT NULL,
        [EncryptionRequired] bit NOT NULL,
        [EncryptionProfileId] int NULL,
        [UpdatedAtUtc] datetime2 NOT NULL,
        [ConcurrencyToken] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_Operations] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Operations_Destinations_DestinationId] FOREIGN KEY ([DestinationId]) REFERENCES [Destinations] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_Operations_EncryptionProfiles_EncryptionProfileId] FOREIGN KEY ([EncryptionProfileId]) REFERENCES [EncryptionProfiles] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [HeaderRules] (
        [Id] int NOT NULL IDENTITY,
        [OperationId] int NOT NULL,
        [HeaderName] nvarchar(100) NOT NULL,
        [Required] bit NOT NULL,
        CONSTRAINT [PK_HeaderRules] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_HeaderRules_Operations_OperationId] FOREIGN KEY ([OperationId]) REFERENCES [Operations] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE TABLE [ParameterRules] (
        [Id] int NOT NULL IDENTITY,
        [OperationId] int NOT NULL,
        [Name] nvarchar(100) NOT NULL,
        [Location] nvarchar(10) NOT NULL,
        [Type] nvarchar(10) NOT NULL,
        [Required] bit NOT NULL,
        [MaxLength] int NULL,
        [Min] bigint NULL,
        [Max] bigint NULL,
        [Pattern] nvarchar(500) NULL,
        CONSTRAINT [PK_ParameterRules] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ParameterRules_Operations_OperationId] FOREIGN KEY ([OperationId]) REFERENCES [Operations] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_ConfigurationHistory_EntityType_EntityKey_ChangedAtUtc] ON [ConfigurationHistory] ([EntityType], [EntityKey], [ChangedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Destinations_Name] ON [Destinations] ([Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_EncryptionProfiles_Name] ON [EncryptionProfiles] ([Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_HeaderRules_OperationId_HeaderName] ON [HeaderRules] ([OperationId], [HeaderName]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Operations_DestinationId] ON [Operations] ([DestinationId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Operations_EncryptionProfileId] ON [Operations] ([EncryptionProfileId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Operations_Key] ON [Operations] ([Key]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_ParameterRules_OperationId_Name] ON [ParameterRules] ([OperationId], [Name]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_RequestLogs_CorrelationId] ON [RequestLogs] ([CorrelationId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_RequestLogs_StartedAtUtc] ON [RequestLogs] ([StartedAtUtc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261111121851_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261111121851_InitialCreate', N'8.0.34');
END;
GO

COMMIT;
GO

