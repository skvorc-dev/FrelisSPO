SELECT "Id" FROM "SfTask" WHERE (("State" > @p0) OR ("Stage" IS NOT NULL AND "Stage" = @p1)) ORDER BY "Id" ASC
