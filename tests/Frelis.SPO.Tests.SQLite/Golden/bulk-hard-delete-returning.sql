DELETE FROM "Note" WHERE ("Title" IS NOT NULL AND COALESCE(substr(CAST("Title" AS BLOB), 1, length(CAST($p0 AS BLOB))) = CAST($p0 AS BLOB), length(CAST($p0 AS BLOB)) = 0)) RETURNING "Id"
