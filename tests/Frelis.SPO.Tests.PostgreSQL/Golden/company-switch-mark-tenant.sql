UPDATE "spo_sequence" SET "CompanyId" = '0195f3a0-0000-7000-8000-0000000000ca' WHERE "entity_id" IN ('7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5d04') AND "CompanyId" = '00000000-0000-0000-0000-000000000000'
ALTER TABLE "CoCustomer" DROP CONSTRAINT "fk_CoCustomer_TenantId_Parent"
ALTER TABLE "CoOrder" DROP CONSTRAINT "fk_CoOrder_TenantId_Customer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_TenantId_CoCustomer"
ALTER TABLE "CoCustomerTags" DROP CONSTRAINT "fk_CoCustomerTags_TenantId_CoTag"
DROP INDEX "ix_CoCustomer_TenantId_Parent"
DROP INDEX "ux_CoCustomer_TenantId_Code"
DROP INDEX "ix_CoOrder_TenantId_Customer"
DROP INDEX "ux_CoOrder_TenantId_Number"
DROP INDEX "ux_CoBranch_TenantId_Country"
DROP INDEX "ix_CoCustomerTags_TenantId_CoTag"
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
ALTER TABLE "CoCustomer" ADD UNIQUE ("TenantId", "CompanyId", "Id")
CREATE INDEX "ix_CoCustomer_TenantId_CompanyId_Parent" ON "CoCustomer" ("TenantId", "CompanyId", "Parent")
CREATE UNIQUE INDEX "ux_CoCustomer_TenantId_CompanyId_Code" ON "CoCustomer" ("TenantId", "CompanyId", "Code")
ALTER TABLE "CoTag" ADD UNIQUE ("TenantId", "CompanyId", "Id")
ALTER TABLE "CoOrder" ADD UNIQUE ("TenantId", "CompanyId", "Id")
CREATE INDEX "ix_CoOrder_TenantId_CompanyId_Customer" ON "CoOrder" ("TenantId", "CompanyId", "Customer")
CREATE UNIQUE INDEX "ux_CoOrder_TenantId_CompanyId_Number" ON "CoOrder" ("TenantId", "CompanyId", "Number")
ALTER TABLE "CoBranch" ADD UNIQUE ("TenantId", "CompanyId", "Id")
CREATE UNIQUE INDEX "ux_CoBranch_TenantId_CompanyId_Country" ON "CoBranch" ("TenantId", "CompanyId", "Country")
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "CoCustomerTags_pkey" PRIMARY KEY ("TenantId", "CompanyId", "CoCustomer", "CoTag")
CREATE INDEX "ix_CoCustomerTags_TenantId_CompanyId_CoTag" ON "CoCustomerTags" ("TenantId", "CompanyId", "CoTag")
ALTER TABLE "CoCustomer" ADD CONSTRAINT "fk_CoCustomer_TenantId_CompanyId_Parent" FOREIGN KEY ("TenantId", "CompanyId", "Parent") REFERENCES "CoCustomer" ("TenantId", "CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoOrder" ADD CONSTRAINT "fk_CoOrder_TenantId_CompanyId_Customer" FOREIGN KEY ("TenantId", "CompanyId", "Customer") REFERENCES "CoCustomer" ("TenantId", "CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_TenantId_CompanyId_CoCustomer" FOREIGN KEY ("TenantId", "CompanyId", "CoCustomer") REFERENCES "CoCustomer" ("TenantId", "CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
ALTER TABLE "CoCustomerTags" ADD CONSTRAINT "fk_CoCustomerTags_TenantId_CompanyId_CoTag" FOREIGN KEY ("TenantId", "CompanyId", "CoTag") REFERENCES "CoTag" ("TenantId", "CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
