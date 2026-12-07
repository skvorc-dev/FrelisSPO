SELECT [Id] FROM [dbo].[SfTask] WHERE (([State] > @p0) OR ([Stage] IS NOT NULL AND [Stage] = @p1 AND DATALENGTH([Stage]) = DATALENGTH(@p1))) ORDER BY [Id] ASC
