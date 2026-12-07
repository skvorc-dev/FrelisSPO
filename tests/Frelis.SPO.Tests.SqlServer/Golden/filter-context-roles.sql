SELECT [Id] FROM [dbo].[SfTask] WHERE ((1 = 1) OR (([Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)))) ORDER BY [Id] ASC
