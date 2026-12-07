UPDATE "spo_sequence" SET "CompanyId" = '0195f3a0-0000-7000-8000-0000000000ca' WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" = '00000000-0000-0000-0000-000000000000'
ALTER TABLE "CoCustomer" DROP CONSTRAINT "fk_CoCustomer_Parent"
ALTER TABLE "CoOrder" DROP CONSTRAINT "fk_CoOrder_Customer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_CoCustomer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_CoTag"
DROP INDEX "ix_CoCustomer_Parent"
DROP INDEX "ux_CoCustomer_Code"
DROP INDEX "ix_CoOrder_Customer"
DROP INDEX "ux_CoOrder_Number"
DROP INDEX "ux_CoBranch_Country"
DROP INDEX "ix_CoCustomerTags_CoTag"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "CoCustomerTags_pkey"
ALTER TABLE "CoCustomer" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoCustomer" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoTag" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoTag" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoOrder" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoOrder" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoBranch" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoBranch" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoCustomerTags" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoCustomerTags" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoCustomer" ADD UNIQUE ("CompanyId", "Id")
CREATE INDEX "ix_CoCustomer_CompanyId_Parent" ON "CoCustomer" ("CompanyId", "Parent")
CREATE UNIQUE INDEX "ux_CoCustomer_CompanyId_Code" ON "CoCustomer" ("CompanyId", "Code")
ALTER TABLE "CoTag" ADD UNIQUE ("CompanyId", "Id")
ALTER TABLE "CoOrder" ADD UNIQUE ("CompanyId", "Id")
CREATE INDEX "ix_CoOrder_CompanyId_Customer" ON "CoOrder" ("CompanyId", "Customer")
CREATE UNIQUE INDEX "ux_CoOrder_CompanyId_Number" ON "CoOrder" ("CompanyId", "Number")
ALTER TABLE "CoBranch" ADD UNIQUE ("CompanyId", "Id")
CREATE UNIQUE INDEX "ux_CoBranch_CompanyId_Country" ON "CoBranch" ("CompanyId", "Country")
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "CoCustomerTags_pkey" PRIMARY KEY ("CompanyId", "CoCustomer", "CoTag")
CREATE INDEX "ix_CoCustomerTags_CompanyId_CoTag" ON "CoCustomerTags" ("CompanyId", "CoTag")
ALTER TABLE "CoCustomer" ADD CONSTRAINT "fk_CoCustomer_CompanyId_Parent" FOREIGN KEY ("CompanyId", "Parent") REFERENCES "CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoOrder" ADD CONSTRAINT "fk_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_CompanyId_CoCustomer" FOREIGN KEY ("CompanyId", "CoCustomer") REFERENCES "CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_CompanyId_CoTag" FOREIGN KEY ("CompanyId", "CoTag") REFERENCES "CoTag" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
