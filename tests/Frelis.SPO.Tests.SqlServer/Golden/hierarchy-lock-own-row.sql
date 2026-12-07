SELECT [Id], [Score] FROM [dbo].[HsReview] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = @p0
