SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Code" FROM "LmFolder" WHERE ("DeletedMark" IS NULL)
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Code" FROM "LmFolder" WHERE ("DeletedMark" IS NOT NULL)
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Code" FROM "LmFolder" WHERE ((CASE WHEN "DeletedMark" IS NULL THEN 0 ELSE 1 END) IS $p0)
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Folder", "Number" FROM "LmPage" WHERE (("Folder" IN ($p0)) AND ("DeletedMark" IS NULL)) ORDER BY "Id" ASC NULLS FIRST
UPDATE "LmFolder" SET "ModifiedAt" = $p0, "DeletedMark" = $p1, "Version" = $p2 WHERE "Id" = $p3 AND "Version" = $p4
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Code" FROM "LmFolder" WHERE ("DeletedMark" IS NOT NULL) LIMIT $p0
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Folder", "Number" FROM "LmPage" WHERE ("Folder" IN ($p0)) ORDER BY "Id" ASC NULLS FIRST
UPDATE "LmFolder" SET "ModifiedAt" = $p0, "DeletedMark" = $p1, "Version" = $p2 WHERE "Id" = $p3 AND "Version" = $p4
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Code" FROM "LmFolder" WHERE ("DeletedMark" IS NULL) LIMIT $p0
SELECT "Id", "CreatedAt", "ModifiedAt", "DeletedMark", "Version", "CreatedBy", "ModifiedBy", "Folder", "Number" FROM "LmPage" WHERE ("Folder" IN ($p0)) ORDER BY "Id" ASC NULLS FIRST
DELETE FROM "LmFolder" WHERE "Id" = $p0 AND "Version" = $p1
