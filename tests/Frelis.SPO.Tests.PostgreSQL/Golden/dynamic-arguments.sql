text: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND "Title" = @p0) ORDER BY "Id" ASC
int: SELECT "Id" FROM "SfTask" WHERE ("Rank" > @p0) ORDER BY "Id" ASC
long: SELECT "Id" FROM "SfTask" WHERE ("Size" IS NOT NULL AND "Size" <= @p0) ORDER BY "Id" ASC
decimal: SELECT "Id" FROM "SfTask" WHERE ("Amount" >= @p0) ORDER BY "Id" ASC
date: SELECT "Id" FROM "SfTask" WHERE ("Due" IS NOT NULL AND "Due" < @p0) ORDER BY "Id" ASC
guid: SELECT "Id" FROM "SfTask" WHERE ("Code" IS NOT NULL AND "Code" = @p0) ORDER BY "Id" ASC
enum: SELECT "Id" FROM "SfTask" WHERE ("State" > @p0) ORDER BY "Id" ASC
bool: SELECT "Id" FROM "SfTask" WHERE ("Active" IS NOT NULL AND "Active" = @p0) ORDER BY "Id" ASC
null: SELECT "Id" FROM "SfTask" WHERE ("Note" IS NULL) ORDER BY "Id" ASC
hostile: SELECT "Id" FROM "SfTask" WHERE ("Title" IS NOT NULL AND strpos("Title" COLLATE "C", @p0 COLLATE "C") > 0) ORDER BY "Id" ASC
list: SELECT "Id" FROM "SfTask" WHERE ("Code" = ANY(@p0)) ORDER BY "Id" ASC
reference: SELECT "Id" FROM "SfTask" WHERE ("Customer" IS NOT NULL AND "Customer" = @p0) ORDER BY "Id" ASC
bytes: SELECT "Id" FROM "SfTask" WHERE ("Data" IS NOT NULL AND "Data" = @p0) ORDER BY "Id" ASC
