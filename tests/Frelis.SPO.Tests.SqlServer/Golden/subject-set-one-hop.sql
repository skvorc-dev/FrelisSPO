SELECT [Id], [CustomerName], [DeliveryNote] FROM [dbo].[SsInvoice] WHERE [TenantId] = @p0 AND (([Customer] IS NOT DISTINCT FROM @p1)) ORDER BY [Id] ASC
