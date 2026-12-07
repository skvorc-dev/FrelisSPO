DELETE FROM [dbo].[LedgerTag] WHERE [TenantId] = @p0 AND (([Ledger] IN (SELECT [Id] FROM [dbo].[Ledger] WHERE [TenantId] = @p1 AND (([Amount] IS NOT DISTINCT FROM @p2)))));
DELETE FROM [dbo].[Ledger] WHERE [TenantId] = @p0 AND (([Amount] IS NOT DISTINCT FROM @p1))
