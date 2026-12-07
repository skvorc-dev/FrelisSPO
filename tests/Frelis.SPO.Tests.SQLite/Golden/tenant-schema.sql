CREATE TABLE "TnCustomer" ("TenantId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Code" TEXT NOT NULL, "Parent" INTEGER, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnCustomer_TenantId_Parent" FOREIGN KEY ("TenantId", "Parent") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE INDEX "ix_TnCustomer_TenantId_Parent" ON "TnCustomer" ("TenantId", "Parent");
CREATE UNIQUE INDEX "ux_TnCustomer_TenantId_Code" ON "TnCustomer" ("TenantId", "Code");
CREATE TABLE "TnTag" ("TenantId" BLOB NOT NULL, "Id" TEXT NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("TenantId", "Id"));
CREATE TABLE "TnOrder" ("TenantId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnOrder_TenantId_Customer" FOREIGN KEY ("TenantId", "Customer") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE INDEX "ix_TnOrder_TenantId_Customer" ON "TnOrder" ("TenantId", "Customer");
CREATE UNIQUE INDEX "ux_TnOrder_TenantId_Number" ON "TnOrder" ("TenantId", "Number") WHERE "Number" <> 0;
CREATE TABLE "TnPassport" ("TenantId" BLOB NOT NULL, "Id" INTEGER NOT NULL, "Customer" INTEGER NOT NULL, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnPassport_TenantId_Customer" FOREIGN KEY ("TenantId", "Customer") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE UNIQUE INDEX "ux_TnPassport_TenantId_Customer" ON "TnPassport" ("TenantId", "Customer");
CREATE TABLE "TnCustomerTags" ("TenantId" BLOB NOT NULL, "TnCustomer" INTEGER NOT NULL, "TnTag" TEXT NOT NULL, PRIMARY KEY ("TenantId", "TnCustomer", "TnTag"), CONSTRAINT "fk_TnCustomerTags_TenantId_TnCustomer" FOREIGN KEY ("TenantId", "TnCustomer") REFERENCES "TnCustomer" ("TenantId", "Id"), CONSTRAINT "fk_TnCustomerTags_TenantId_TnTag" FOREIGN KEY ("TenantId", "TnTag") REFERENCES "TnTag" ("TenantId", "Id"));
CREATE INDEX "ix_TnCustomerTags_TenantId_TnTag" ON "TnCustomerTags" ("TenantId", "TnTag");
CREATE TABLE "spo_sequence" ("TenantId" BLOB NOT NULL, "entity_id" BLOB NOT NULL, "field_no" INTEGER NOT NULL, "series_key" TEXT NOT NULL, "next_value" INTEGER NOT NULL, PRIMARY KEY ("TenantId", "entity_id", "field_no", "series_key"))
