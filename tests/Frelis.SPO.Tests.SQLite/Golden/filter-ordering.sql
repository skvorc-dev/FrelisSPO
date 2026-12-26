SELECT "Id" FROM "SfTask" WHERE (((("Rank" < $p0) OR ("Rank" <= $p1)) OR ("Size" IS NOT NULL AND "Size" > $p2)) OR ("Size" IS NOT NULL AND "Size" >= $p3)) ORDER BY "Id" ASC NULLS FIRST
