plain items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" = FALSE) ORDER BY "Name" COLLATE "C" ASC, "Id" ASC LIMIT @p0 OFFSET @p1
plain count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" = FALSE)) AS t
plain totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" = FALSE)
filtered items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" = FALSE)) ORDER BY "Amount" DESC, "Id" ASC LIMIT @p2 OFFSET @p3
filtered count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" = FALSE))) AS t
filtered totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" = FALSE))
two-keys items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" = FALSE) ORDER BY "Bucket" ASC, "Name" COLLATE "C" ASC, "Id" ASC LIMIT @p0 OFFSET @p1
two-keys count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" = FALSE)) AS t
two-keys totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" = FALSE)
grouped count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" = FALSE) GROUP BY "Bucket") AS t
last: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" = FALSE) ORDER BY "Bucket" DESC, "Id" DESC LIMIT @p0
element at: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" = FALSE) ORDER BY "Bucket" ASC, "Id" ASC LIMIT @p0 OFFSET @p1
all counterexample: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE ((NOT ("Bucket" > @p0)) AND ("IsDeleted" = FALSE)))
contains: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE (("Name" IS NOT NULL AND "Name" = @p0) AND ("IsDeleted" = FALSE)))
