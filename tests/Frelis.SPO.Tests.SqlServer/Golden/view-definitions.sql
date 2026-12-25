-- VdOpenView
CREATE VIEW [dbo].[v_VdOpenView] AS SELECT [Id] AS [Id], [Number] AS [Number], [Qty] AS [Qty] FROM [dbo].[VdInvoice] WHERE (([State] IS NOT DISTINCT FROM 1) AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdBigOpenView
CREATE VIEW [dbo].[v_VdBigOpenView] AS SELECT [Id] AS [Id], [Number] AS [Number] FROM [dbo].[v_VdOpenView] WHERE ([Qty] > 5);
-- VdOpenAnyView
CREATE VIEW [dbo].[v_VdOpenAnyView] AS SELECT [Id] AS [Id], [Number] AS [Number] FROM [dbo].[VdInvoice] WHERE ([State] IS NOT DISTINCT FROM 1);
-- VdTextView
CREATE VIEW [dbo].[v_VdTextView] AS SELECT [Id] AS [Id], [Number] AS [Number] FROM [dbo].[VdInvoice] WHERE (([Number] IS NOT NULL AND [Number] = N'o''brien /* c */ -- ; \ "q" é中' AND DATALENGTH([Number]) = DATALENGTH(N'o''brien /* c */ -- ; \ "q" é中')) AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdLikeView
CREATE VIEW [dbo].[v_VdLikeView] AS SELECT [Id] AS [Id], [Number] AS [Number] FROM [dbo].[VdInvoice] WHERE (([Number] IS NOT NULL AND [Number] LIKE REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(N'x%_[', N'\', N'\\'), N'%', N'\%'), N'_', N'\_'), N'[', N'\['), N']', N'\]') + N'%' ESCAPE N'\') AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdDecimalView
CREATE VIEW [dbo].[v_VdDecimalView] AS SELECT [Id] AS [Id], [Total] AS [Total] FROM [dbo].[VdInvoice] WHERE (([Total] IS NOT DISTINCT FROM CAST(12.50 AS decimal(4, 2))) AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdEnumView
CREATE VIEW [dbo].[v_VdEnumView] AS SELECT [Id] AS [Id], [State] AS [State] FROM [dbo].[VdInvoice] WHERE (([State] IS NOT DISTINCT FROM 2) AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdMoodView
CREATE VIEW [dbo].[v_VdMoodView] AS SELECT [Id] AS [Id], [Mood] AS [Mood] FROM [dbo].[VdInvoice] WHERE (([Mood] IS NOT NULL AND [Mood] = N'paid' AND DATALENGTH([Mood]) = DATALENGTH(N'paid')) AND ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdPathView
CREATE VIEW [dbo].[v_VdPathView] AS SELECT [t].[Id] AS [Id], [t_r2].[Name] AS [Country], [t_r1].[Name] AS [Customer] FROM [dbo].[VdInvoice] AS [t] LEFT JOIN [dbo].[VdCustomer] AS [t_r1] ON [t].[Customer] = [t_r1].[Id] LEFT JOIN [dbo].[VdCountry] AS [t_r2] ON [t_r1].[Country] = [t_r2].[Id] WHERE ([t].[IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit));
-- VdAliasView
CREATE VIEW [dbo].[v_VdAliasView] AS SELECT [Id] AS [Id], [Number] AS [InvoiceNumber] FROM [dbo].[VdInvoice] WHERE ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit));
-- VdRegionTotals
CREATE VIEW [dbo].[v_VdRegionTotals] AS SELECT [Region] AS [Id], COUNT_BIG(*) AS [Invoices], COALESCE(SUM(CAST([Qty] AS bigint)), 0) AS [Qty] FROM [dbo].[VdInvoice] WHERE ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)) GROUP BY [Region];
-- VdPairView
CREATE VIEW [dbo].[v_VdPairView] AS SELECT COALESCE(REPLACE(REPLACE((CAST([Region] AS nvarchar(max)) COLLATE Latin1_General_100_BIN2), N'\', N'\\'), N'|', N'\|'), N'\N') + N'|' + COALESCE(REPLACE(REPLACE((CAST([Number] AS nvarchar(max)) COLLATE Latin1_General_100_BIN2), N'\', N'\\'), N'|', N'\|'), N'\N') AS [Id], COUNT_BIG(*) AS [Invoices], [Number] AS [Number], [Region] AS [Region] FROM [dbo].[VdInvoice] WHERE ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)) GROUP BY [Region], [Number];
-- VdDuplicateIdView
CREATE VIEW [dbo].[v_VdDuplicateIdView] AS SELECT [Region] AS [Id], [Number] AS [Number] FROM [dbo].[VdInvoice] WHERE ([IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit));
-- VdRefundView
CREATE VIEW [dbo].[v_VdRefundView] AS SELECT [h].[Id] AS [Id], [h_2].[Bank] AS [Bank] FROM [dbo].[HqDocument] AS [h] INNER JOIN [dbo].[HqRefund] AS [h_2] ON [h_2].[Id] = [h].[Id] WHERE (([h].[spo_type] = CONVERT(uniqueidentifier, '05fae5d4-c3b2-618a-4f50-4a7b8c102d3e')) AND ([h].[IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
-- VdNoteView
CREATE VIEW [dbo].[v_VdNoteView] AS SELECT [h].[Id] AS [Id], [h].[Number] AS [Number] FROM [dbo].[HqDocument] AS [h] WHERE (([h].[spo_type] IN (CONVERT(uniqueidentifier, '03fae5d4-c3b2-618a-4f50-4a7b8c102d3e'), CONVERT(uniqueidentifier, '04fae5d4-c3b2-618a-4f50-4a7b8c102d3e'), CONVERT(uniqueidentifier, '05fae5d4-c3b2-618a-4f50-4a7b8c102d3e'))) AND ([h].[IsDeleted] IS NOT DISTINCT FROM CAST(0 AS bit)));
