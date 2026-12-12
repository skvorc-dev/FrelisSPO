UPDATE [dbo].[Invoice] SET [IsDeleted] = @p0, [DeletedAt] = @p1 OUTPUT inserted.[Id] WHERE ([IsDeleted] IS NOT DISTINCT FROM @p2)
