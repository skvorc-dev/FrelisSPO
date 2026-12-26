equal: SELECT "Id" FROM "SfTask" WHERE ("Title" IS $p0) ORDER BY "Id" ASC NULLS FIRST
not-equal: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT $p0) ORDER BY "Id" ASC NULLS FIRST
null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NULL) ORDER BY "Id" ASC NULLS FIRST
not-null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NOT NULL) ORDER BY "Id" ASC NULLS FIRST
ordering: SELECT "Id" FROM "SfTask" WHERE (((("Rank" < $p0) OR ("Rank" <= $p1)) OR ("Rank" > $p2)) OR ("Rank" >= $p3)) ORDER BY "Id" ASC NULLS FIRST
long: SELECT "Id" FROM "SfTask" WHERE (("Size" IS NOT NULL AND "Size" > $p0) AND ("Size" IS NOT NULL AND "Size" <= $p1)) ORDER BY "Id" ASC NULLS FIRST
null-and: SELECT "Id" FROM "SfTask" WHERE (("Size" IS NULL) AND ("Rank" IS $p0)) ORDER BY "Id" ASC NULLS FIRST
date: SELECT "Id" FROM "SfTask" WHERE ("Due" IS NOT NULL AND "Due" < $p0) ORDER BY "Id" ASC NULLS FIRST
guid: SELECT "Id" FROM "SfTask" WHERE ("Code" IS $p0) ORDER BY "Id" ASC NULLS FIRST
nullable-guid: SELECT "Id" FROM "SfTask" WHERE ("Branch" IS NOT $p0) ORDER BY "Id" ASC NULLS FIRST
enum-order: SELECT "Id" FROM "SfTask" WHERE ("State" > $p0) ORDER BY "Id" ASC NULLS FIRST
enum-text-equal: SELECT "Id" FROM "SfTask" WHERE ("Stage" IS $p0) ORDER BY "Id" ASC NULLS FIRST
enum-text-not-equal: SELECT "Id" FROM "SfTask" WHERE ("Stage" IS NOT $p0) ORDER BY "Id" ASC NULLS FIRST
bool-true: SELECT "Id" FROM "SfTask" WHERE ("Active" IS $p0) ORDER BY "Id" ASC NULLS FIRST
bool-false: SELECT "Id" FROM "SfTask" WHERE ("Active" IS $p0) ORDER BY "Id" ASC NULLS FIRST
starts-with: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND COALESCE(substr(CAST("Title" AS BLOB), 1, length(CAST($p0 AS BLOB))) = CAST($p0 AS BLOB), length(CAST($p0 AS BLOB)) = 0)) ORDER BY "Id" ASC NULLS FIRST
ends-with: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND COALESCE(substr(CAST("Title" AS BLOB), length(CAST("Title" AS BLOB)) - length(CAST($p0 AS BLOB)) + 1) = CAST($p0 AS BLOB), length(CAST($p0 AS BLOB)) = 0)) ORDER BY "Id" ASC NULLS FIRST
contains: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NOT NULL AND COALESCE(instr(CAST("Note" AS BLOB), CAST($p0 AS BLOB)) > 0, length(CAST($p0 AS BLOB)) = 0)) ORDER BY "Id" ASC NULLS FIRST
like-wildcards: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND COALESCE(instr(CAST("Title" AS BLOB), CAST($p0 AS BLOB)) > 0, length(CAST($p0 AS BLOB)) = 0)) ORDER BY "Id" ASC NULLS FIRST
in-guid: SELECT "Id" FROM "SfTask" WHERE ("Code" IN ($p0, $p1, $p2, $p3)) ORDER BY "Id" ASC NULLS FIRST
in-text: SELECT "Id" FROM "SfTask" WHERE ("Title" IN ($p0, $p1)) ORDER BY "Id" ASC NULLS FIRST
in-null: SELECT "Id" FROM "SfTask" WHERE ((("Branch" IS NOT NULL) AND ("Branch" IN ($p0))) OR ("Branch" IS NULL)) ORDER BY "Id" ASC NULLS FIRST
in-int: SELECT "Id" FROM "SfTask" WHERE ("Rank" IN ($p0, $p1, $p2, $p3)) ORDER BY "Id" ASC NULLS FIRST
reference-key: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NOT NULL AND "Customer" = $p0) ORDER BY "Id" ASC NULLS FIRST
reference-null: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NULL) ORDER BY "Id" ASC NULLS FIRST
reference-both: SELECT "Id" FROM "SfTask" WHERE (("Customer" IS NOT NULL) AND ("Customer" IS NOT $p0)) ORDER BY "Id" ASC NULLS FIRST
not: SELECT "Id" FROM "SfTask" WHERE ((NOT (("Active" IS $p0) AND ("Rank" IS $p1))) OR (NOT ("Active" IS $p2))) ORDER BY "Id" ASC NULLS FIRST
grouping: SELECT "Id" FROM "SfTask" WHERE ((("Title" IS $p0) OR ("Title" IS $p1)) AND ("Rank" > $p2)) ORDER BY "Id" ASC NULLS FIRST
quote-injection: SELECT "Id" FROM "SfTask" WHERE (("Title" IS $p0) OR ("Note" IS NOT NULL AND "Note" = $p1)) ORDER BY "Id" ASC NULLS FIRST
system-fields: SELECT "Id" FROM "SfTask" WHERE (("CreatedBy" IS NOT NULL AND "CreatedBy" = $p0) AND ("ModifiedBy" IS NOT NULL)) ORDER BY "Id" ASC NULLS FIRST
