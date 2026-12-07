SELECT [Ledger], [Tag] FROM [dbo].[LedgerTag] WHERE [TenantId] = @p0 AND (([Ledger] IN (@p1, @p2)))
