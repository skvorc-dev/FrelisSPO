UPDATE [dbo].[QfNote] SET [Text] = @p0 WHERE [Id] = @p1 AND ((([CreatedBy] IS NOT NULL AND [CreatedBy] = @p2 AND DATALENGTH([CreatedBy]) = DATALENGTH(@p2)) AND ([Amount] < @p3)))
