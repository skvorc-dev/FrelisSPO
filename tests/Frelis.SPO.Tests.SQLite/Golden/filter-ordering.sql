SELECT "Id" FROM "SfTask" WHERE (((("Rank" < $p0) OR ("Rank" <= $p1)) OR COALESCE("Size" > $p2, 0)) OR COALESCE("Size" >= $p3, 0)) ORDER BY "Id" ASC NULLS FIRST
