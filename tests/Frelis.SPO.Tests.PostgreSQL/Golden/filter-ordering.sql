SELECT "Id" FROM "SfTask" WHERE (((("Rank" < @p0) OR ("Rank" <= @p1)) OR COALESCE("Size" > @p2, FALSE)) OR COALESCE("Size" >= @p3, FALSE)) ORDER BY "Id" ASC
