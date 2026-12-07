text: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)) ORDER BY [Id] ASC
int: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Rank] > @p0) ORDER BY [Id] ASC
long: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Size] IS NOT NULL AND [Size] <= @p0) ORDER BY [Id] ASC
decimal: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Amount] >= @p0) ORDER BY [Id] ASC
date: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Due] IS NOT NULL AND [Due] < @p0) ORDER BY [Id] ASC
guid: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Code] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
enum: SELECT [Id] FROM [dbo].[SfTask] WHERE ([State] > @p0) ORDER BY [Id] ASC
bool: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Active] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
null: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Note] IS NULL) ORDER BY [Id] ASC
hostile: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] LIKE N'%' + REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') + N'%' ESCAPE N'\') ORDER BY [Id] ASC
list: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Code] IN (@p0, @p1)) ORDER BY [Id] ASC
reference: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Customer] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
bytes: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Data] IS NOT NULL AND [Data] = @p0 AND DATALENGTH([Data]) = DATALENGTH(@p0)) ORDER BY [Id] ASC
