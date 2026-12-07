SELECT [Id] FROM [dbo].[SfTask] WHERE (([CreatedBy] IS NULL) OR ([ModifiedBy] IS NOT NULL)) ORDER BY [Id] ASC
