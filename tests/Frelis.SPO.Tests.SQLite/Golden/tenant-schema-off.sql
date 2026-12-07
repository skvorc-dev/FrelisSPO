CREATE TABLE "TnCustomer" ("Id" INTEGER NOT NULL, "Code" TEXT NOT NULL, "Parent" INTEGER, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnCustomer_Parent" FOREIGN KEY ("Parent") REFERENCES "TnCustomer" ("Id"));
CREATE INDEX "ix_TnCustomer_Parent" ON "TnCustomer" ("Parent");
CREATE UNIQUE INDEX "ux_TnCustomer_Code" ON "TnCustomer" ("Code");
CREATE TABLE "TnTag" ("Id" TEXT NOT NULL, "Name" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "TnOrder" ("Id" INTEGER NOT NULL, "Customer" INTEGER, "Number" INTEGER NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnOrder_Customer" FOREIGN KEY ("Customer") REFERENCES "TnCustomer" ("Id"));
CREATE INDEX "ix_TnOrder_Customer" ON "TnOrder" ("Customer");
CREATE UNIQUE INDEX "ux_TnOrder_Number" ON "TnOrder" ("Number") WHERE "Number" <> 0;
CREATE TABLE "TnPassport" ("Id" INTEGER NOT NULL, "Customer" INTEGER NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnPassport_Customer" FOREIGN KEY ("Customer") REFERENCES "TnCustomer" ("Id"));
CREATE UNIQUE INDEX "ux_TnPassport_Customer" ON "TnPassport" ("Customer");
CREATE TABLE "TnCustomerTags" ("TnCustomer" INTEGER NOT NULL, "TnTag" TEXT NOT NULL, PRIMARY KEY ("TnCustomer", "TnTag"), CONSTRAINT "fk_TnCustomerTags_TnCustomer" FOREIGN KEY ("TnCustomer") REFERENCES "TnCustomer" ("Id"), CONSTRAINT "fk_TnCustomerTags_TnTag" FOREIGN KEY ("TnTag") REFERENCES "TnTag" ("Id"));
CREATE INDEX "ix_TnCustomerTags_TnTag" ON "TnCustomerTags" ("TnTag");
CREATE TABLE "spo_sequence" ("entity_id" BLOB NOT NULL, "field_no" INTEGER NOT NULL, "series_key" TEXT NOT NULL, "next_value" INTEGER NOT NULL, PRIMARY KEY ("entity_id", "field_no", "series_key"))
