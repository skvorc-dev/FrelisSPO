SELECT [Ledger], [Tag], [CompanyId] FROM [dbo].[LedgerTag] WHERE [TenantId] = @p0 AND ([CompanyId] IN (@p1, @p2)) AND (([Ledger] IN (@p3, @p4)))
