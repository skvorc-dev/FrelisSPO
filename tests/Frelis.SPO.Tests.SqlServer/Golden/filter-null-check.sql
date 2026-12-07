SELECT [Id] FROM [dbo].[SfTask] WHERE ((([Note] IS NULL) OR ([Size] IS NOT NULL)) OR ([Customer] IS NULL)) ORDER BY [Id] ASC
