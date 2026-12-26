equal: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND "Title" = @p0) ORDER BY "Id" ASC
not-equal: SELECT "Id" FROM "SfTask" WHERE ("Title" IS DISTINCT FROM @p0) ORDER BY "Id" ASC
null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NULL) ORDER BY "Id" ASC
not-null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NOT NULL) ORDER BY "Id" ASC
ordering: SELECT "Id" FROM "SfTask" WHERE (((("Rank" < @p0) OR ("Rank" <= @p1)) OR ("Rank" > @p2)) OR ("Rank" >= @p3)) ORDER BY "Id" ASC
long: SELECT "Id" FROM "SfTask" WHERE (("Size" IS NOT NULL AND "Size" > @p0) AND ("Size" IS NOT NULL AND "Size" <= @p1)) ORDER BY "Id" ASC
null-and: SELECT "Id" FROM "SfTask" WHERE (("Size" IS NULL) AND ("Rank" IS NOT NULL AND "Rank" = @p0)) ORDER BY "Id" ASC
date: SELECT "Id" FROM "SfTask" WHERE ("Due" IS NOT NULL AND "Due" < @p0) ORDER BY "Id" ASC
guid: SELECT "Id" FROM "SfTask" WHERE ("Code" IS NOT NULL AND "Code" = @p0) ORDER BY "Id" ASC
nullable-guid: SELECT "Id" FROM "SfTask" WHERE ("Branch" IS DISTINCT FROM @p0) ORDER BY "Id" ASC
enum-order: SELECT "Id" FROM "SfTask" WHERE ("State" > @p0) ORDER BY "Id" ASC
enum-text-equal: SELECT "Id" FROM "SfTask" WHERE ("Stage" IS NOT NULL AND "Stage" = @p0) ORDER BY "Id" ASC
enum-text-not-equal: SELECT "Id" FROM "SfTask" WHERE ("Stage" IS DISTINCT FROM @p0) ORDER BY "Id" ASC
bool-true: SELECT "Id" FROM "SfTask" WHERE ("Active" IS NOT NULL AND "Active" = @p0) ORDER BY "Id" ASC
bool-false: SELECT "Id" FROM "SfTask" WHERE ("Active" IS NOT NULL AND "Active" = @p0) ORDER BY "Id" ASC
starts-with: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND left("Title", length(@p0)) COLLATE "C" = (@p0) COLLATE "C") ORDER BY "Id" ASC
ends-with: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND right("Title", length(@p0)) COLLATE "C" = (@p0) COLLATE "C") ORDER BY "Id" ASC
contains: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NOT NULL AND strpos("Note" COLLATE "C", @p0 COLLATE "C") > 0) ORDER BY "Id" ASC
like-wildcards: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND strpos("Title" COLLATE "C", @p0 COLLATE "C") > 0) ORDER BY "Id" ASC
in-guid: SELECT "Id" FROM "SfTask" WHERE ("Code" = ANY(@p0)) ORDER BY "Id" ASC
in-text: SELECT "Id" FROM "SfTask" WHERE ("Title" = ANY(@p0)) ORDER BY "Id" ASC
in-null: SELECT "Id" FROM "SfTask" WHERE ((("Branch" IS NOT NULL) AND ("Branch" = ANY(@p0))) OR ("Branch" IS NULL)) ORDER BY "Id" ASC
in-int: SELECT "Id" FROM "SfTask" WHERE ("Rank" = ANY(@p0)) ORDER BY "Id" ASC
reference-key: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NOT NULL AND "Customer" = @p0) ORDER BY "Id" ASC
reference-null: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NULL) ORDER BY "Id" ASC
reference-both: SELECT "Id" FROM "SfTask" WHERE (("Customer" IS NOT NULL) AND ("Customer" IS DISTINCT FROM @p0)) ORDER BY "Id" ASC
not: SELECT "Id" FROM "SfTask" WHERE ((NOT (("Active" IS NOT NULL AND "Active" = @p0) AND ("Rank" IS NOT NULL AND "Rank" = @p1))) OR (NOT ("Active" IS NOT NULL AND "Active" = @p2))) ORDER BY "Id" ASC
grouping: SELECT "Id" FROM "SfTask" WHERE ((("Title" IS NOT NULL AND "Title" = @p0) OR ("Title" IS NOT NULL AND "Title" = @p1)) AND ("Rank" > @p2)) ORDER BY "Id" ASC
quote-injection: SELECT "Id" FROM "SfTask" WHERE (("Title" IS NOT NULL AND "Title" = @p0) OR ("Note" IS NOT NULL AND "Note" = @p1)) ORDER BY "Id" ASC
system-fields: SELECT "Id" FROM "SfTask" WHERE (("CreatedBy" IS NOT NULL AND "CreatedBy" = @p0) AND ("ModifiedBy" IS NOT NULL)) ORDER BY "Id" ASC
