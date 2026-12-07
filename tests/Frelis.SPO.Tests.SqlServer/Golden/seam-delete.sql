DELETE FROM [dbo].[QfNote] WHERE [Id] = @p0 AND ((([CreatedBy] IS NOT NULL AND [CreatedBy] = @p1 AND DATALENGTH([CreatedBy]) = DATALENGTH(@p1)) AND ([Amount] < @p2)))
