UPDATE [dbo].[Invoice] SET [ModifiedAt] = @p0, [ModifiedBy] = @p1, [IsDeleted] = @p2, [DeletedAt] = @p3, [DeletedBy] = @p4, [Version] = @p5 WHERE [Id] = @p6 AND [Version] = @p7
