DELETE FROM "Note" WHERE ("Title" IS NOT NULL AND left("Title", length(@p0)) COLLATE "C" = (@p0) COLLATE "C") RETURNING "Id"
