UPDATE [dbo].[Invoice] SET [Title] = @p0, [Version] = ([Version] + @p1), [ModifiedAt] = @p2 WHERE (([Amount] > @p3) AND ([IsDeleted] IS NOT DISTINCT FROM @p4))
