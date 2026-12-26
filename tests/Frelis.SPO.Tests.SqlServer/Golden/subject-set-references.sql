SELECT [Id] FROM [dbo].[SsApproval] WHERE [TenantId] = @p0 AND (([Approver] IS NOT DISTINCT FROM @p1)) ORDER BY [Id] ASC
