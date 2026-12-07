SELECT [Id] FROM [dbo].[SfTask] WHERE ([Due] IS NOT NULL AND [Due] < @p0) ORDER BY [Id] ASC
