INSERT INTO "DkOrder" ("CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Code") VALUES ($p0, $p1, $p2, $p3, $p4, $p5, $p6, $p7, $p8) RETURNING "Id"
INSERT INTO "DkLine" ("Order") VALUES ($p0) RETURNING "Id"
INSERT INTO "DkLine" ("Order") VALUES ($p0) RETURNING "Id"
INSERT INTO "DkLine" ("Order") VALUES ($p0) RETURNING "Id"
--
INSERT INTO "DkRing" ("Name", "Next") VALUES ($p0, $p1) RETURNING "Id"
INSERT INTO "DkRing" ("Name", "Next") VALUES ($p0, $p1) RETURNING "Id"
UPDATE "DkRing" SET "Next" = $p0 WHERE "Id" = $p1
