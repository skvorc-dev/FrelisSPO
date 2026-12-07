SELECT [Id], [Title], NULL, NULL, [Pages] FROM [dbo].[DlScan] WHERE ([Pages] > @p0) ORDER BY [Id] ASC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY
