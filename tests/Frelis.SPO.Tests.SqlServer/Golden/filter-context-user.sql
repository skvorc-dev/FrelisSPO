SELECT [Id] FROM [dbo].[SfTask] WHERE ([CreatedBy] IS NOT NULL AND [CreatedBy] = @p0 AND DATALENGTH([CreatedBy]) = DATALENGTH(@p0)) ORDER BY [Id] ASC
