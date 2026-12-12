UPDATE [dbo].[Invoice] SET [Title] = @p0, [Version] = ([Version] + @p1) OUTPUT inserted.[Id], inserted.[Version] WHERE ([Amount] > @p2)
