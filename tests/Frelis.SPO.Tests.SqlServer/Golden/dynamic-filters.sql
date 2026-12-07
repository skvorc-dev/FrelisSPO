equal: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)) ORDER BY [Id] ASC
not-equal: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NULL OR [Title] <> @p0 OR DATALENGTH([Title]) <> DATALENGTH(@p0)) ORDER BY [Id] ASC
null: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Note] IS NULL) ORDER BY [Id] ASC
not-null: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Note] IS NOT NULL) ORDER BY [Id] ASC
ordering: SELECT [Id] FROM [dbo].[SfTask] WHERE (((([Rank] < @p0) OR ([Rank] <= @p1)) OR ([Rank] > @p2)) OR ([Rank] >= @p3)) ORDER BY [Id] ASC
long: SELECT [Id] FROM [dbo].[SfTask] WHERE (([Size] IS NOT NULL AND [Size] > @p0) AND ([Size] IS NOT NULL AND [Size] <= @p1)) ORDER BY [Id] ASC
null-and: SELECT [Id] FROM [dbo].[SfTask] WHERE (([Size] IS NULL) AND ([Rank] IS NOT DISTINCT FROM @p0)) ORDER BY [Id] ASC
date: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Due] IS NOT NULL AND [Due] < @p0) ORDER BY [Id] ASC
guid: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Code] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
nullable-guid: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Branch] IS DISTINCT FROM @p0) ORDER BY [Id] ASC
enum-order: SELECT [Id] FROM [dbo].[SfTask] WHERE ([State] > @p0) ORDER BY [Id] ASC
enum-text-equal: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Stage] IS NOT NULL AND [Stage] = @p0 AND DATALENGTH([Stage]) = DATALENGTH(@p0)) ORDER BY [Id] ASC
enum-text-not-equal: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Stage] IS NULL OR [Stage] <> @p0 OR DATALENGTH([Stage]) <> DATALENGTH(@p0)) ORDER BY [Id] ASC
bool-true: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Active] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
bool-false: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Active] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
starts-with: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] LIKE REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') + N'%' ESCAPE N'\') ORDER BY [Id] ASC
ends-with: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] LIKE N'%' + REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') ESCAPE N'\') ORDER BY [Id] ASC
contains: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Note] IS NOT NULL AND [Note] LIKE N'%' + REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') + N'%' ESCAPE N'\') ORDER BY [Id] ASC
like-wildcards: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Title] IS NOT NULL AND [Title] LIKE N'%' + REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@p0, N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') + N'%' ESCAPE N'\') ORDER BY [Id] ASC
in-guid: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Code] IN (@p0, @p1, @p2, @p3)) ORDER BY [Id] ASC
in-text: SELECT [Id] FROM [dbo].[SfTask] WHERE (([Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)) OR ([Title] = @p1 AND DATALENGTH([Title]) = DATALENGTH(@p1))) ORDER BY [Id] ASC
in-null: SELECT [Id] FROM [dbo].[SfTask] WHERE ((([Branch] IS NOT NULL) AND ([Branch] IN (@p0))) OR ([Branch] IS NULL)) ORDER BY [Id] ASC
in-int: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Rank] IN (@p0, @p1, @p2, @p3)) ORDER BY [Id] ASC
reference-key: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Customer] IS NOT DISTINCT FROM @p0) ORDER BY [Id] ASC
reference-null: SELECT [Id] FROM [dbo].[SfTask] WHERE ([Customer] IS NULL) ORDER BY [Id] ASC
reference-both: SELECT [Id] FROM [dbo].[SfTask] WHERE (([Customer] IS NOT NULL) AND ([Customer] IS DISTINCT FROM @p0)) ORDER BY [Id] ASC
not: SELECT [Id] FROM [dbo].[SfTask] WHERE ((NOT (([Active] IS NOT DISTINCT FROM @p0) AND ([Rank] IS NOT DISTINCT FROM @p1))) OR (NOT ([Active] IS NOT DISTINCT FROM @p2))) ORDER BY [Id] ASC
grouping: SELECT [Id] FROM [dbo].[SfTask] WHERE ((([Title] IS NOT NULL AND [Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)) OR ([Title] IS NOT NULL AND [Title] = @p1 AND DATALENGTH([Title]) = DATALENGTH(@p1))) AND ([Rank] > @p2)) ORDER BY [Id] ASC
quote-injection: SELECT [Id] FROM [dbo].[SfTask] WHERE (([Title] IS NOT NULL AND [Title] = @p0 AND DATALENGTH([Title]) = DATALENGTH(@p0)) OR ([Note] IS NOT NULL AND [Note] = @p1 AND DATALENGTH([Note]) = DATALENGTH(@p1))) ORDER BY [Id] ASC
system-fields: SELECT [Id] FROM [dbo].[SfTask] WHERE (([CreatedBy] IS NOT NULL AND [CreatedBy] = @p0 AND DATALENGTH([CreatedBy]) = DATALENGTH(@p0)) AND ([ModifiedBy] IS NOT NULL)) ORDER BY [Id] ASC
