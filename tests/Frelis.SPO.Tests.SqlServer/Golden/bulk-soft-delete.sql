UPDATE [dbo].[Invoice] SET [IsDeleted] = @p0, [DeletedAt] = @p1, [Version] = ([Version] + @p2) WHERE ([IsDeleted] IS NOT DISTINCT FROM @p3)
