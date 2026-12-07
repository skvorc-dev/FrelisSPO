SELECT "Id" FROM "SfTask" WHERE (("State" > @p0) OR ("Stage" IS NOT DISTINCT FROM @p1)) ORDER BY "Id" ASC
