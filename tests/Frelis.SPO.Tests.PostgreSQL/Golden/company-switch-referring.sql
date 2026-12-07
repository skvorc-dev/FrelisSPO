ALTER TABLE "CoOrder" DROP CONSTRAINT "fk_CoOrder_Customer"
DROP INDEX "ux_CoCustomer_Code"
DROP INDEX "ix_CoOrder_Customer"
ALTER TABLE "CoCustomer" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoCustomer" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoTag" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '0195f3a0-0000-7000-8000-0000000000ca'
ALTER TABLE "CoTag" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "CoCustomer" ADD UNIQUE ("CompanyId", "Id")
CREATE UNIQUE INDEX "ux_CoCustomer_CompanyId_Code" ON "CoCustomer" ("CompanyId", "Code")
ALTER TABLE "CoTag" ADD UNIQUE ("CompanyId", "Id")
CREATE INDEX "ix_CoOrder_CompanyId_Customer" ON "CoOrder" ("CompanyId", "Customer")
ALTER TABLE "CoOrder" ADD CONSTRAINT "fk_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "CoCustomer" ("CompanyId", "Id") DEFERRABLE INITIALLY IMMEDIATE
