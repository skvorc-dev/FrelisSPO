-- None
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = $p0;
-- Shared
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = $p0;
-- Shared, no wait
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = $p0;
-- Exclusive
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = $p0;
-- Exclusive, no wait
SELECT "Id", "Title", "Amount" FROM "Note" WHERE "Id" = $p0
