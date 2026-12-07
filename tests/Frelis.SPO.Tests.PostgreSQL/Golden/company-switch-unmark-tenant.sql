INSERT INTO "spo_sequence" ("TenantId", "CompanyId", "entity_id", "field_no", "series_key", "next_value") SELECT "TenantId", '00000000-0000-0000-0000-000000000000', "entity_id", "field_no", "series_key", MAX("next_value") FROM "spo_sequence" WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" <> '00000000-0000-0000-0000-000000000000' GROUP BY "TenantId", "entity_id", "field_no", "series_key" ON CONFLICT ("TenantId", "CompanyId", "entity_id", "field_no", "series_key") DO UPDATE SET "next_value" = GREATEST("spo_sequence"."next_value", EXCLUDED."next_value")
DELETE FROM "spo_sequence" WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" <> '00000000-0000-0000-0000-000000000000'
ALTER TABLE "CoCustomer" DROP CONSTRAINT "fk_CoCustomer_TenantId_CompanyId_Parent"
ALTER TABLE "CoOrder" DROP CONSTRAINT "fk_CoOrder_TenantId_CompanyId_Customer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_TenantId_CompanyId_CoCustomer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_TenantId_CompanyId_CoTag"
DROP INDEX "ix_CoCustomer_TenantId_CompanyId_Parent"
DROP INDEX "ux_CoCustomer_TenantId_CompanyId_Code"
ALTER TABLE "CoCustomer" DROP CONSTRAINT "CoCustomer_TenantId_CompanyId_Id_key"
ALTER TABLE "CoTag" DROP CONSTRAINT "CoTag_TenantId_CompanyId_Id_key"
DROP INDEX "ix_CoOrder_TenantId_CompanyId_Customer"
DROP INDEX "ux_CoOrder_TenantId_CompanyId_Number"
ALTER TABLE "CoOrder" DROP CONSTRAINT "CoOrder_TenantId_CompanyId_Id_key"
DROP INDEX "ux_CoBranch_TenantId_CompanyId_Country"
ALTER TABLE "CoBranch" DROP CONSTRAINT "CoBranch_TenantId_CompanyId_Id_key"
DROP INDEX "ix_CoCustomerTags_TenantId_CompanyId_CoTag"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "CoCustomerTags_pkey"
ALTER TABLE "CoCustomer" DROP COLUMN "CompanyId"
ALTER TABLE "CoTag" DROP COLUMN "CompanyId"
ALTER TABLE "CoOrder" DROP COLUMN "CompanyId"
ALTER TABLE "CoBranch" DROP COLUMN "CompanyId"
ALTER TABLE "CoCustomerTags" DROP COLUMN "CompanyId"
CREATE INDEX "ix_CoCustomer_TenantId_Parent" ON "CoCustomer" ("TenantId", "Parent")
CREATE UNIQUE INDEX "ux_CoCustomer_TenantId_Code" ON "CoCustomer" ("TenantId", "Code")
CREATE INDEX "ix_CoOrder_TenantId_Customer" ON "CoOrder" ("TenantId", "Customer")
CREATE UNIQUE INDEX "ux_CoOrder_TenantId_Number" ON "CoOrder" ("TenantId", "Number")
CREATE UNIQUE INDEX "ux_CoBranch_TenantId_Country" ON "CoBranch" ("TenantId", "Country")
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "CoCustomerTags_pkey" PRIMARY KEY ("TenantId", "CoCustomer", "CoTag")
CREATE INDEX "ix_CoCustomerTags_TenantId_CoTag" ON "CoCustomerTags" ("TenantId", "CoTag")
ALTER TABLE "CoCustomer" ADD CONSTRAINT "fk_CoCustomer_TenantId_Parent" FOREIGN KEY ("TenantId", "Parent") REFERENCES "CoCustomer" ("TenantId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoOrder" ADD CONSTRAINT "fk_CoOrder_TenantId_Customer" FOREIGN KEY ("TenantId", "Customer") REFERENCES "CoCustomer" ("TenantId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_TenantId_CoCustomer" FOREIGN KEY ("TenantId", "CoCustomer") REFERENCES "CoCustomer" ("TenantId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_TenantId_CoTag" FOREIGN KEY ("TenantId", "CoTag") REFERENCES "CoTag" ("TenantId", "Id") DEFERRABLE INITIALLY IMMEDIATE
