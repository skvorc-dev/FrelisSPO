-- VdOpenView
CREATE VIEW "v_VdOpenView" AS SELECT "Id" AS "Id", "Number" AS "Number", "Qty" AS "Qty" FROM "VdInvoice" WHERE (("State" IS 1) AND ("IsDeleted" IS 0));
-- VdBigOpenView
CREATE VIEW "v_VdBigOpenView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "v_VdOpenView" WHERE ("Qty" > 5);
-- VdOpenAnyView
CREATE VIEW "v_VdOpenAnyView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE ("State" IS 1);
-- VdTextView
CREATE VIEW "v_VdTextView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE (("Number" IS 'o''brien /* c */ -- ; \ "q" é中') AND ("IsDeleted" IS 0));
-- VdLikeView
CREATE VIEW "v_VdLikeView" AS SELECT "Id" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE (("Number" IS NOT NULL AND COALESCE(substr(CAST("Number" AS BLOB), 1, length(CAST('x%_[' AS BLOB))) = CAST('x%_[' AS BLOB), length(CAST('x%_[' AS BLOB)) = 0)) AND ("IsDeleted" IS 0));
-- VdDecimalView
CREATE VIEW "v_VdDecimalView" AS SELECT "Id" AS "Id", "Total" AS "Total" FROM "VdInvoice" WHERE (("Total" IS 1250) AND ("IsDeleted" IS 0));
-- VdEnumView
CREATE VIEW "v_VdEnumView" AS SELECT "Id" AS "Id", "State" AS "State" FROM "VdInvoice" WHERE (("State" IS 2) AND ("IsDeleted" IS 0));
-- VdMoodView
CREATE VIEW "v_VdMoodView" AS SELECT "Id" AS "Id", "Mood" AS "Mood" FROM "VdInvoice" WHERE (("Mood" IS 'paid') AND ("IsDeleted" IS 0));
-- VdPathView
CREATE VIEW "v_VdPathView" AS SELECT "t"."Id" AS "Id", "t_r2"."Name" AS "Country", "t_r1"."Name" AS "Customer" FROM "VdInvoice" AS "t" LEFT JOIN "VdCustomer" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" LEFT JOIN "VdCountry" AS "t_r2" ON "t_r1"."Country" = "t_r2"."Id" WHERE ("t"."IsDeleted" IS 0);
-- VdAliasView
CREATE VIEW "v_VdAliasView" AS SELECT "Id" AS "Id", "Number" AS "InvoiceNumber" FROM "VdInvoice" WHERE ("IsDeleted" IS 0);
-- VdRegionTotals
CREATE VIEW "v_VdRegionTotals" AS SELECT "Region" AS "Id", COUNT(*) AS "Invoices", COALESCE(SUM("Qty"), 0) AS "Qty" FROM "VdInvoice" WHERE ("IsDeleted" IS 0) GROUP BY "Region";
-- VdPairView
CREATE VIEW "v_VdPairView" AS SELECT COALESCE(REPLACE(REPLACE("Region", '\', '\\'), '|', '\|'), '\N') || '|' || COALESCE(REPLACE(REPLACE("Number", '\', '\\'), '|', '\|'), '\N') AS "Id", COUNT(*) AS "Invoices", "Number" AS "Number", "Region" AS "Region" FROM "VdInvoice" WHERE ("IsDeleted" IS 0) GROUP BY "Region", "Number";
-- VdDuplicateIdView
CREATE VIEW "v_VdDuplicateIdView" AS SELECT "Region" AS "Id", "Number" AS "Number" FROM "VdInvoice" WHERE ("IsDeleted" IS 0);
-- VdRefundView
CREATE VIEW "v_VdRefundView" AS SELECT "h"."Id" AS "Id", "h_2"."Bank" AS "Bank" FROM "HqDocument" AS "h" INNER JOIN "HqRefund" AS "h_2" ON "h_2"."Id" = "h"."Id" WHERE (("h"."spo_type" = X'4A7B8C102D3E4F508A61B2C3D4E5FA05') AND ("h"."IsDeleted" IS 0));
-- VdNoteView
CREATE VIEW "v_VdNoteView" AS SELECT "h"."Id" AS "Id", "h"."Number" AS "Number" FROM "HqDocument" AS "h" WHERE (("h"."spo_type" IN (X'4A7B8C102D3E4F508A61B2C3D4E5FA03', X'4A7B8C102D3E4F508A61B2C3D4E5FA04', X'4A7B8C102D3E4F508A61B2C3D4E5FA05')) AND ("h"."IsDeleted" IS 0));
