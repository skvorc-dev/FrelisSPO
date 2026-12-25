plain items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS $p0) ORDER BY "Name" ASC NULLS FIRST, "Id" ASC NULLS FIRST LIMIT $p1 OFFSET $p2
plain count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS $p0))
plain totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" IS $p0)
filtered items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ((("Bucket" > $p0) AND ("Name" IS NOT $p1)) AND ("IsDeleted" IS $p2)) ORDER BY "Amount" DESC NULLS LAST, "Id" ASC NULLS FIRST LIMIT $p3 OFFSET $p4
filtered count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ((("Bucket" > $p0) AND ("Name" IS NOT $p1)) AND ("IsDeleted" IS $p2)))
filtered totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ((("Bucket" > $p0) AND ("Name" IS NOT $p1)) AND ("IsDeleted" IS $p2))
two-keys items: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS $p0) ORDER BY "Bucket" ASC NULLS FIRST, "Name" ASC NULLS FIRST, "Id" ASC NULLS FIRST LIMIT $p1 OFFSET $p2
two-keys count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS $p0))
two-keys totals: SELECT COALESCE(SUM("Amount"), 0), COUNT(*), MAX("Bucket") FROM "PgRow" WHERE ("IsDeleted" IS $p0)
grouped count: SELECT COUNT(*) FROM (SELECT 1 FROM "PgRow" WHERE ("IsDeleted" IS $p0) GROUP BY "Bucket")
last: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS $p0) ORDER BY "Bucket" DESC NULLS LAST, "Id" DESC NULLS LAST LIMIT $p1
element at: SELECT "Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Name", "Amount", "Bucket" FROM "PgRow" WHERE ("IsDeleted" IS $p0) ORDER BY "Bucket" ASC NULLS FIRST, "Id" ASC NULLS FIRST LIMIT $p1 OFFSET $p2
all counterexample: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE ((NOT ("Bucket" > $p0)) AND ("IsDeleted" IS $p1)))
contains: SELECT EXISTS(SELECT 1 FROM "PgRow" WHERE (("Name" IS $p0) AND ("IsDeleted" IS $p1)))
