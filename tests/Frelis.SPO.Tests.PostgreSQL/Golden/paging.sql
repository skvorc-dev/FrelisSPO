plain items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) ORDER BY "Name" COLLATE "C" ASC, "Id" ASC LIMIT @p1 OFFSET @p2
plain count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0)) AS t
plain totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0)
filtered items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" IS NOT DISTINCT FROM @p2)) ORDER BY "Amount" DESC, "Id" ASC LIMIT @p3 OFFSET @p4
filtered count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" IS NOT DISTINCT FROM @p2))) AS t
filtered totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ((("Bucket" > @p0) AND ("Name" IS DISTINCT FROM @p1)) AND ("IsDeleted" IS NOT DISTINCT FROM @p2))
two-keys items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) ORDER BY "Bucket" ASC, "Name" COLLATE "C" ASC, "Id" ASC LIMIT @p1 OFFSET @p2
two-keys count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0)) AS t
two-keys totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0)
grouped count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) GROUP BY "Bucket") AS t
last: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) ORDER BY "Bucket" DESC, "Id" DESC LIMIT @p1
element at: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) ORDER BY "Bucket" ASC, "Id" ASC LIMIT @p1 OFFSET @p2
all counterexample: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE ((NOT ("Bucket" > @p0)) AND ("IsDeleted" IS NOT DISTINCT FROM @p1)))
contains: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE (("Name" IS NOT DISTINCT FROM @p0) AND ("IsDeleted" IS NOT DISTINCT FROM @p1)))
