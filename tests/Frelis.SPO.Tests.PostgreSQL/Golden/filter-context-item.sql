SELECT "Id" FROM "SfTask" WHERE (("Rank" <= @p0) AND ("Title" IS NOT NULL AND left("Title", length(@p1)) COLLATE "C" = (@p1) COLLATE "C")) ORDER BY "Id" ASC
