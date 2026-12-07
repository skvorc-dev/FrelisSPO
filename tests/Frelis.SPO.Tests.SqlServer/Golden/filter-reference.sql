SELECT [Id] FROM [dbo].[SfTask] WHERE (([Customer] IS NOT DISTINCT FROM @p0) OR ([Customer] IS NOT NULL)) ORDER BY [Id] ASC
