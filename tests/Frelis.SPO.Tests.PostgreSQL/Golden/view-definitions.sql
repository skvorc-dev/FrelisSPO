-- VdOpenView
CREATE VIEW "v_VdOpenView" AS SELECT "Id" AS "Id", "Number" AS "Number", "Qty" AS "Qty" FROM "VdInvoice" WHERE (("State" IS NOT DISTINCT FROM 1) AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdBigOpenView
CREATE VIEW "v_VdBigOpenView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "v_VdOpenView" WHERE ("Qty" > 5);
-- VdOpenAnyView
CREATE VIEW "v_VdOpenAnyView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE ("State" IS NOT DISTINCT FROM 1);
-- VdTextView
CREATE VIEW "v_VdTextView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE (("Number" IS NOT DISTINCT FROM E'o''brien /* c */ -- ; \\ "q" é中') AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdLikeView
CREATE VIEW "v_VdLikeView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE (("Number" IS NOT NULL AND left("Number", length('x%_[')) COLLATE "C" = ('x%_[') COLLATE "C") AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdDecimalView
CREATE VIEW "v_VdDecimalView" AS SELECT "Id" AS "Id", "Total" AS "Total" FROM "VdInvoice" WHERE (("Total" IS NOT DISTINCT FROM 12.50) AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdEnumView
CREATE VIEW "v_VdEnumView" AS SELECT "Id" AS "Id", "State" AS "State" FROM "VdInvoice" WHERE (("State" IS NOT DISTINCT FROM 2) AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdMoodView
CREATE VIEW "v_VdMoodView" AS SELECT "Id" AS "Id", "Mood" AS "Mood" FROM "VdInvoice" WHERE (("Mood" IS NOT DISTINCT FROM 'paid') AND ("IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdPathView
CREATE VIEW "v_VdPathView" AS SELECT "t"."Id" AS "Id", "t_r2"."Name" AS "Country", "t_r1"."Name" AS "Customer" FROM "VdInvoice" AS "t" LEFT JOIN "VdCustomer" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" LEFT JOIN "VdCountry" AS "t_r2" ON "t_r1"."Country" = "t_r2"."Id" WHERE ("t"."IsDeleted" IS NOT DISTINCT FROM FALSE);
-- VdAliasView
CREATE VIEW "v_VdAliasView" AS SELECT "Id" AS "Id", "Number" AS "InvoiceNumber" FROM "VdInvoice" WHERE ("IsDeleted" IS NOT DISTINCT FROM FALSE);
-- VdRegionTotals
CREATE VIEW "v_VdRegionTotals" AS SELECT "Region" AS "Id", COUNT(*) AS "Invoices", COALESCE(SUM("Qty"), 0) AS "Qty" FROM "VdInvoice" WHERE ("IsDeleted" IS NOT DISTINCT FROM FALSE) GROUP BY "Region";
-- VdPairView
CREATE VIEW "v_VdPairView" AS SELECT COALESCE(replace(replace("Region", E'\\', E'\\\\'), '|', E'\\|'), E'\\N') || '|' || COALESCE(replace(replace("Number", E'\\', E'\\\\'), '|', E'\\|'), E'\\N') AS "Id", COUNT(*) AS "Invoices", "Number" AS "Number", "Region" AS "Region" FROM "VdInvoice" WHERE ("IsDeleted" IS NOT DISTINCT FROM FALSE) GROUP BY "Region", "Number";
-- VdDuplicateIdView
CREATE VIEW "v_VdDuplicateIdView" AS SELECT "Region" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE ("IsDeleted" IS NOT DISTINCT FROM FALSE);
-- VdRefundView
CREATE VIEW "v_VdRefundView" AS SELECT "h"."Id" AS "Id", "h_2"."Bank" AS "Bank" FROM "HqDocument" AS "h" INNER JOIN "HqRefund" AS "h_2" ON "h_2"."Id" = "h"."Id" WHERE (("h"."spo_type" = '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa05'::uuid) AND ("h"."IsDeleted" IS NOT DISTINCT FROM FALSE));
-- VdNoteView
CREATE VIEW "v_VdNoteView" AS SELECT "h"."Id" AS "Id", "h"."Number" AS "Number" FROM "HqDocument" AS "h" WHERE (("h"."spo_type" IN ('4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa03'::uuid, '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa04'::uuid, '4a7b8c10-2d3e-4f50-8a61-b2c3d4e5fa05'::uuid)) AND ("h"."IsDeleted" IS NOT DISTINCT FROM FALSE));
