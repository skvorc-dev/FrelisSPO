SET XACT_ABORT ON;
BEGIN TRANSACTION;
-- Migration application:2 operator's change (checksum checksum)
EXEC sys.sp_executesql N'SELECT N''value''''); DROP TABLE notes; --'', ''$value'' /* $value */ -- $value'
;
INSERT INTO [app].[spo_migrations] ([stream], [version], [name], [kind], [adopted_from], [checksum], [model_hash], [additive], [state], [applied_at], [spo_version], [duration_ms]) VALUES (N'application', 2, N'operator''s change', N'migration', NULL, N'checksum', N'model', CAST(1 AS bit), N'applied', N'1970-01-01T00:00:00.000000Z', N'test', 0);
COMMIT TRANSACTION;
