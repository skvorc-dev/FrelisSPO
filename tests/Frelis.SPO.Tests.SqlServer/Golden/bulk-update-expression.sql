UPDATE [dbo].[Invoice] SET [Amount] = COALESCE(([Amount] * @p0), @p1), [ModifiedBy] = NULL
