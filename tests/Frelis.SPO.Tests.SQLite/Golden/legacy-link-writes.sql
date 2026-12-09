INSERT INTO "LwAccountTeams" ("CreatedAt", "ModifiedAt", "DeletedMark", "LockCount", "CreatedBy", "ModifiedBy", "Account", "Team") VALUES ($p0, $p1, $p2, $p3, $p4, $p5, $p6, $p7) RETURNING "Id"
UPDATE "LwAccountTeams" SET "ModifiedAt" = $p0, "DeletedMark" = $p1, "LockCount" = $p2 WHERE "Id" = $p3 AND ("LockCount" = $p4 OR ("LockCount" IS NULL AND $p4 = 0))
UPDATE "LwAccountTeams" SET "ModifiedAt" = $p0, "DeletedMark" = $p1, "LockCount" = $p2 WHERE "Id" = $p3 AND ("LockCount" = $p4 OR ("LockCount" IS NULL AND $p4 = 0))
