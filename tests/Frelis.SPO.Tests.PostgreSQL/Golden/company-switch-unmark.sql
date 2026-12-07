INSERT INTO "spo_sequence" ("CompanyId", "entity_id", "field_no", "series_key", "next_value") SELECT '00000000-0000-0000-0000-000000000000', "entity_id", "field_no", "series_key", MAX("next_value") FROM "spo_sequence" WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" <> '00000000-0000-0000-0000-000000000000' GROUP BY "entity_id", "field_no", "series_key" ON CONFLICT ("CompanyId", "entity_id", "field_no", "series_key") DO UPDATE SET "next_value" = GREATEST("spo_sequence"."next_value", EXCLUDED."next_value")
DELETE FROM "spo_sequence" WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" <> '00000000-0000-0000-0000-000000000000'
ALTER TABLE "CoCustomer" DROP CONSTRAINT "fk_CoCustomer_CompanyId_Parent"
ALTER TABLE "CoOrder" DROP CONSTRAINT "fk_CoOrder_CompanyId_Customer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_CompanyId_CoCustomer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_CompanyId_CoTag"
DROP INDEX "ix_CoCustomer_CompanyId_Parent"
DROP INDEX "ux_CoCustomer_CompanyId_Code"
ALTER TABLE "CoCustomer" DROP CONSTRAINT "CoCustomer_CompanyId_Id_key"
ALTER TABLE "CoTag" DROP CONSTRAINT "CoTag_CompanyId_Id_key"
DROP INDEX "ix_CoOrder_CompanyId_Customer"
DROP INDEX "ux_CoOrder_CompanyId_Number"
ALTER TABLE "CoOrder" DROP CONSTRAINT "CoOrder_CompanyId_Id_key"
DROP INDEX "ux_CoBranch_CompanyId_Country"
ALTER TABLE "CoBranch" DROP CONSTRAINT "CoBranch_CompanyId_Id_key"
DROP INDEX "ix_CoCustomerTags_CompanyId_CoTag"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "CoCustomerTags_pkey"
ALTER TABLE "CoCustomer" DROP COLUMN "CompanyId"
ALTER TABLE "CoTag" DROP COLUMN "CompanyId"
ALTER TABLE "CoOrder" DROP COLUMN "CompanyId"
ALTER TABLE "CoBranch" DROP COLUMN "CompanyId"
ALTER TABLE "CoCustomerTags" DROP COLUMN "CompanyId"
CREATE INDEX "ix_CoCustomer_Parent" ON "CoCustomer" ("Parent")
CREATE UNIQUE INDEX "ux_CoCustomer_Code" ON "CoCustomer" ("Code")
CREATE INDEX "ix_CoOrder_Customer" ON "CoOrder" ("Customer")
CREATE UNIQUE INDEX "ux_CoOrder_Number" ON "CoOrder" ("Number")
CREATE UNIQUE INDEX "ux_CoBranch_Country" ON "CoBranch" ("Country")
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "CoCustomerTags_pkey" PRIMARY KEY ("CoCustomer", "CoTag")
CREATE INDEX "ix_CoCustomerTags_CoTag" ON "CoCustomerTags" ("CoTag")
ALTER TABLE "CoCustomer" ADD CONSTRAINT "fk_CoCustomer_Parent" FOREIGN KEY ("Parent") REFERENCES "CoCustomer" ("Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoOrder" ADD CONSTRAINT "fk_CoOrder_Customer" FOREIGN KEY ("Customer") REFERENCES "CoCustomer" ("Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_CoCustomer" FOREIGN KEY ("CoCustomer") REFERENCES "CoCustomer" ("Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_CoTag" FOREIGN KEY ("CoTag") REFERENCES "CoTag" ("Id") DEFERRABLE INITIALLY IMMEDIATE
