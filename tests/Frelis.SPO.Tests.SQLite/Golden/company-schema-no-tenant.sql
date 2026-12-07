CREATE TABLE "CoCustomer" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Code" TEXT NOT NULL, "Parent" INTEGER, "Country" INTEGER, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoCustomer_CompanyId_Parent" FOREIGN KEY ("CompanyId", "Parent") REFERENCES "CoCustomer" ("CompanyId", "Id"), CONSTRAINT "fk_CoCustomer_Country" FOREIGN KEY ("Country") REFERENCES "CoCountry" ("Id"));
CREATE INDEX "ix_CoCustomer_CompanyId_Parent" ON "CoCustomer" ("CompanyId", "Parent");
CREATE INDEX "ix_CoCustomer_Country" ON "CoCustomer" ("Country");
CREATE UNIQUE INDEX "ux_CoCustomer_CompanyId_Code" ON "CoCustomer" ("CompanyId", "Code");
CREATE TABLE "CoCountry" ("Id" INTEGER NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "CoTag" ("CompanyId" BLOB NOT NULL, "Id" TEXT NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "CoOrder" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "CoCustomer" ("CompanyId", "Id"));
CREATE INDEX "ix_CoOrder_CompanyId_Customer" ON "CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_CoOrder_CompanyId_Number" ON "CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE TABLE "CoBranch" ("CompanyId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Country" INTEGER NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "CoCountry" ("Id"));
CREATE UNIQUE INDEX "ux_CoBranch_CompanyId_Country" ON "CoBranch" ("CompanyId", "Country");
CREATE TABLE "CoCustomerTags" ("CompanyId" BLOB NOT NULL, "CoCustomer" INTEGER NOT NULL, "CoTag" TEXT NOT NULL, PRIMARY KEY ("CompanyId", "CoCustomer", "CoTag"), CONSTRAINT "fk_CoCustomerTags_CompanyId_CoCustomer" FOREIGN KEY ("CompanyId", "CoCustomer") REFERENCES "CoCustomer" ("CompanyId", "Id"), CONSTRAINT "fk_CoCustomerTags_CompanyId_CoTag" FOREIGN KEY ("CompanyId", "CoTag") REFERENCES "CoTag" ("CompanyId", "Id"));
CREATE INDEX "ix_CoCustomerTags_CompanyId_CoTag" ON "CoCustomerTags" ("CompanyId", "CoTag");
CREATE TABLE "spo_sequence" ("CompanyId" BLOB NOT NULL, "entity_id" BLOB NOT NULL, "field_no" INTEGER NOT NULL, "series_key" TEXT NOT NULL, "next_value" INTEGER NOT NULL, PRIMARY KEY ("CompanyId", "entity_id", "field_no", "series_key"))
