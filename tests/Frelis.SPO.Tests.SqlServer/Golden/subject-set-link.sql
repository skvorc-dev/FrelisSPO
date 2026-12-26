SELECT [Customer], [Tag] FROM [dbo].[SsCustomerTag] WHERE [TenantId] = @p0 AND (([Customer] IS NOT DISTINCT FROM @p1)) ORDER BY [Customer] ASC, [Tag] ASC
