UPDATE [dbo].[Ledger] SET [Amount] = ([Amount] - @p0) WHERE [TenantId] = @p1 AND ([CompanyId] IN (@p2, @p3)) AND (([Amount] < @p4))
