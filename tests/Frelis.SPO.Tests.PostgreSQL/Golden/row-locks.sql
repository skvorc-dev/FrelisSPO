-- None
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = @p0;
-- Shared
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = @p0 FOR SHARE;
-- Shared, no wait
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = @p0 FOR SHARE NOWAIT;
-- Exclusive
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = @p0 FOR NO KEY UPDATE;
-- Exclusive, no wait
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = @p0 FOR NO KEY UPDATE NOWAIT;
-- lock wait 10000 ms
SET LOCAL lock_timeout = 10000;
-- lock wait 1500 ms
SET LOCAL lock_timeout = 1500
