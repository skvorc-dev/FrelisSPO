EXEC(N'CREATE TRIGGER [dbo].[trg_spo_audit_guard] ON [dbo].[spo_audit] AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
    IF TRY_CONVERT(bigint, SESSION_CONTEXT(N''spo.audit_purge'')) = CURRENT_TRANSACTION_ID() RETURN;
    IF EXISTS (SELECT 1 FROM inserted)
        AND (SELECT COUNT_BIG(*) FROM deleted) = (SELECT COUNT_BIG(*) FROM deleted AS d INNER JOIN inserted AS i ON i.[tenant_id] = d.[tenant_id] AND i.[id] = d.[id]
            WHERE d.[seq] IS NULL AND i.[seq] IS NOT NULL
            AND ISNULL(DATALENGTH(i.[tenant_id]), -1) = ISNULL(DATALENGTH(d.[tenant_id]), -1) AND (d.[tenant_id] IS NULL OR CONVERT(varbinary(max), i.[tenant_id]) = CONVERT(varbinary(max), d.[tenant_id]))
            AND ISNULL(DATALENGTH(i.[id]), -1) = ISNULL(DATALENGTH(d.[id]), -1) AND (d.[id] IS NULL OR CONVERT(varbinary(max), i.[id]) = CONVERT(varbinary(max), d.[id]))
            AND ISNULL(DATALENGTH(i.[company_id]), -1) = ISNULL(DATALENGTH(d.[company_id]), -1) AND (d.[company_id] IS NULL OR CONVERT(varbinary(max), i.[company_id]) = CONVERT(varbinary(max), d.[company_id]))
            AND ISNULL(DATALENGTH(i.[occurred_at]), -1) = ISNULL(DATALENGTH(d.[occurred_at]), -1) AND (d.[occurred_at] IS NULL OR CONVERT(varbinary(max), i.[occurred_at]) = CONVERT(varbinary(max), d.[occurred_at]))
            AND ISNULL(DATALENGTH(i.[actor_id]), -1) = ISNULL(DATALENGTH(d.[actor_id]), -1) AND (d.[actor_id] IS NULL OR CONVERT(varbinary(max), i.[actor_id]) = CONVERT(varbinary(max), d.[actor_id]))
            AND ISNULL(DATALENGTH(i.[actor]), -1) = ISNULL(DATALENGTH(d.[actor]), -1) AND (d.[actor] IS NULL OR CONVERT(varbinary(max), i.[actor]) = CONVERT(varbinary(max), d.[actor]))
            AND ISNULL(DATALENGTH(i.[on_behalf_id]), -1) = ISNULL(DATALENGTH(d.[on_behalf_id]), -1) AND (d.[on_behalf_id] IS NULL OR CONVERT(varbinary(max), i.[on_behalf_id]) = CONVERT(varbinary(max), d.[on_behalf_id]))
            AND ISNULL(DATALENGTH(i.[on_behalf]), -1) = ISNULL(DATALENGTH(d.[on_behalf]), -1) AND (d.[on_behalf] IS NULL OR CONVERT(varbinary(max), i.[on_behalf]) = CONVERT(varbinary(max), d.[on_behalf]))
            AND ISNULL(DATALENGTH(i.[kind]), -1) = ISNULL(DATALENGTH(d.[kind]), -1) AND (d.[kind] IS NULL OR CONVERT(varbinary(max), i.[kind]) = CONVERT(varbinary(max), d.[kind]))
            AND ISNULL(DATALENGTH(i.[entity_id]), -1) = ISNULL(DATALENGTH(d.[entity_id]), -1) AND (d.[entity_id] IS NULL OR CONVERT(varbinary(max), i.[entity_id]) = CONVERT(varbinary(max), d.[entity_id]))
            AND ISNULL(DATALENGTH(i.[entity_name]), -1) = ISNULL(DATALENGTH(d.[entity_name]), -1) AND (d.[entity_name] IS NULL OR CONVERT(varbinary(max), i.[entity_name]) = CONVERT(varbinary(max), d.[entity_name]))
            AND ISNULL(DATALENGTH(i.[entity_key]), -1) = ISNULL(DATALENGTH(d.[entity_key]), -1) AND (d.[entity_key] IS NULL OR CONVERT(varbinary(max), i.[entity_key]) = CONVERT(varbinary(max), d.[entity_key]))
            AND ISNULL(DATALENGTH(i.[row_version]), -1) = ISNULL(DATALENGTH(d.[row_version]), -1) AND (d.[row_version] IS NULL OR CONVERT(varbinary(max), i.[row_version]) = CONVERT(varbinary(max), d.[row_version]))
            AND ISNULL(DATALENGTH(i.[related_entity_id]), -1) = ISNULL(DATALENGTH(d.[related_entity_id]), -1) AND (d.[related_entity_id] IS NULL OR CONVERT(varbinary(max), i.[related_entity_id]) = CONVERT(varbinary(max), d.[related_entity_id]))
            AND ISNULL(DATALENGTH(i.[related_entity_key]), -1) = ISNULL(DATALENGTH(d.[related_entity_key]), -1) AND (d.[related_entity_key] IS NULL OR CONVERT(varbinary(max), i.[related_entity_key]) = CONVERT(varbinary(max), d.[related_entity_key]))
            AND ISNULL(DATALENGTH(i.[entry_hash]), -1) = ISNULL(DATALENGTH(d.[entry_hash]), -1) AND (d.[entry_hash] IS NULL OR CONVERT(varbinary(max), i.[entry_hash]) = CONVERT(varbinary(max), d.[entry_hash]))
            AND ISNULL(DATALENGTH(i.[transaction_id]), -1) = ISNULL(DATALENGTH(d.[transaction_id]), -1) AND (d.[transaction_id] IS NULL OR CONVERT(varbinary(max), i.[transaction_id]) = CONVERT(varbinary(max), d.[transaction_id]))
            AND ISNULL(DATALENGTH(i.[correlation_id]), -1) = ISNULL(DATALENGTH(d.[correlation_id]), -1) AND (d.[correlation_id] IS NULL OR CONVERT(varbinary(max), i.[correlation_id]) = CONVERT(varbinary(max), d.[correlation_id]))
            AND ISNULL(DATALENGTH(i.[causation_id]), -1) = ISNULL(DATALENGTH(d.[causation_id]), -1) AND (d.[causation_id] IS NULL OR CONVERT(varbinary(max), i.[causation_id]) = CONVERT(varbinary(max), d.[causation_id]))
            AND ISNULL(DATALENGTH(i.[reason]), -1) = ISNULL(DATALENGTH(d.[reason]), -1) AND (d.[reason] IS NULL OR CONVERT(varbinary(max), i.[reason]) = CONVERT(varbinary(max), d.[reason]))
            AND ISNULL(DATALENGTH(i.[client_info]), -1) = ISNULL(DATALENGTH(d.[client_info]), -1) AND (d.[client_info] IS NULL OR CONVERT(varbinary(max), i.[client_info]) = CONVERT(varbinary(max), d.[client_info])))
        RETURN;
    THROW 51381, N''Audit table spo_audit is append-only (SPO1381)'', 1;
END')
EXEC(N'CREATE TRIGGER [dbo].[trg_app_spo_audit_seal_guard] ON [dbo].[app_spo_audit_seal] AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
    IF TRY_CONVERT(bigint, SESSION_CONTEXT(N''spo.audit_purge'')) = CURRENT_TRANSACTION_ID() RETURN;
    THROW 51381, N''Audit table app_spo_audit_seal is append-only (SPO1381)'', 1;
END')
