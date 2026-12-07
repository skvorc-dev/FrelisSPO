-- None
SELECT [Id], [Title], [Amount] FROM [dbo].[Note] WHERE [Id] = @p0;
-- Shared
SELECT [Id], [Title], [Amount] FROM [dbo].[Note] WITH (REPEATABLEREAD, ROWLOCK) WHERE [Id] = @p0;
-- Shared, no wait
SELECT [Id], [Title], [Amount] FROM [dbo].[Note] WITH (REPEATABLEREAD, ROWLOCK, NOWAIT) WHERE [Id] = @p0;
-- Exclusive
SELECT [Id], [Title], [Amount] FROM [dbo].[Note] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = @p0;
-- Exclusive, no wait
SELECT [Id], [Title], [Amount] FROM [dbo].[Note] WITH (UPDLOCK, ROWLOCK, NOWAIT) WHERE [Id] = @p0;
-- lock wait 10000 ms
SET LOCK_TIMEOUT 10000;
-- lock wait 1500 ms
SET LOCK_TIMEOUT 1500
