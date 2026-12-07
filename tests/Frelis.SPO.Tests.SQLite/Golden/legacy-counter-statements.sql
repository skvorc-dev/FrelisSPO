UPDATE "LcDoc" SET "ModifiedAt" = $p0, "LockCount" = $p1, "Number" = $p2 WHERE "Id" = $p3 AND ("LockCount" = $p4 OR ("LockCount" IS NULL AND $p4 = 0))
SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "LockCount", "CreatedBy", "ModifiedBy", "DeletedBy", "Code", "Number" FROM "LcDoc" WHERE (((COALESCE("LockCount", 0) IS $p0) AND ((COALESCE("LockCount", 0) IS NOT NULL) AND (COALESCE("LockCount", 0) IN ($p1, $p2)))) AND ("IsDeleted" IS $p3)) ORDER BY COALESCE("LockCount", 0) ASC NULLS FIRST, "Id" ASC NULLS FIRST
SELECT MAX("LockCount") FROM (SELECT COALESCE("LockCount", 0) AS "LockCount" FROM "LcDoc" WHERE ("IsDeleted" IS $p0))
UPDATE "LcDoc" SET "ModifiedAt" = $p0, "IsDeleted" = $p1, "DeletedAt" = $p2, "LockCount" = $p3 WHERE "Id" = $p4 AND ("LockCount" = $p5 OR ("LockCount" IS NULL AND $p5 = 0))
SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "LockCount", "CreatedBy", "ModifiedBy", "DeletedBy", "Code", "Number" FROM "LcDoc" WHERE ("IsDeleted" IS $p0) LIMIT $p1
DELETE FROM "LcDoc" WHERE "Id" = $p0 AND ("LockCount" = $p1 OR ("LockCount" IS NULL AND $p1 = 0))
