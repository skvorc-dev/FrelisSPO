text: SELECT "Id" FROM "SfTask" WHERE ("Title" IS $p0) ORDER BY "Id" ASC NULLS FIRST
int: SELECT "Id" FROM "SfTask" WHERE ("Rank" > $p0) ORDER BY "Id" ASC NULLS FIRST
long: SELECT "Id" FROM "SfTask" WHERE ("Size" IS NOT NULL AND "Size" <= $p0) ORDER BY "Id" ASC NULLS FIRST
decimal: refused (SPO1013)
date: SELECT "Id" FROM "SfTask" WHERE ("Due" IS NOT NULL AND "Due" < $p0) ORDER BY "Id" ASC NULLS FIRST
guid: SELECT "Id" FROM "SfTask" WHERE ("Code" IS $p0) ORDER BY "Id" ASC NULLS FIRST
enum: SELECT "Id" FROM "SfTask" WHERE ("State" > $p0) ORDER BY "Id" ASC NULLS FIRST
bool: SELECT "Id" FROM "SfTask" WHERE ("Active" IS $p0) ORDER BY "Id" ASC NULLS FIRST
null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NULL) ORDER BY "Id" ASC NULLS FIRST
hostile: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND COALESCE(instr(CAST("Title" AS BLOB), CAST($p0 AS BLOB)) > 0, length(CAST($p0 AS BLOB)) = 0)) ORDER BY "Id" ASC NULLS FIRST
list: SELECT "Id" FROM "SfTask" WHERE ("Code" IN ($p0, $p1)) ORDER BY "Id" ASC NULLS FIRST
reference: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NOT NULL AND "Customer" = $p0) ORDER BY "Id" ASC NULLS FIRST
bytes: SELECT "Id" FROM "SfTask" WHERE ("Data" IS NOT NULL AND "Data" = $p0) ORDER BY "Id" ASC NULLS FIRST
