UPDATE [dbo].[Invoice] SET [ModifiedAt] = @p0, [IsDeleted] = @p1, [DeletedAt] = @p2, [ModifiedBy] = @p3, [DeletedBy] = @p4, [Version] = @p5 WHERE [Id] = @p6 AND [Version] = @p7
