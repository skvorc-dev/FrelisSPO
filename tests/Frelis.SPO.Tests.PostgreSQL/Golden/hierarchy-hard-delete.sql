DELETE FROM "HsCreditNote" WHERE "Id" = @p0;
DELETE FROM "HsDocument" WHERE "Id" = @p0 AND "Version" = @p1
