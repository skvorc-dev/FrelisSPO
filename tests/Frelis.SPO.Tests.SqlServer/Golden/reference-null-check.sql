SELECT [Id], [Customer], [Region], [Rank], [Ledger] FROM [dbo].[Order] WHERE ([Region] IS NULL) ORDER BY [Id] ASC
