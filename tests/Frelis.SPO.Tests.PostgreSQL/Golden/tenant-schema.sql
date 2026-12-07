CREATE TABLE "TnCustomer" ("TenantId" uuid NOT NULL, "Id" integer NOT NULL, "Code" character varying(20) COLLATE "C" NOT NULL, "Parent" integer, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnCustomer_TenantId_Parent" FOREIGN KEY ("TenantId", "Parent") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE TABLE "TnTag" ("TenantId" uuid NOT NULL, "Id" character varying(40) COLLATE "C" NOT NULL, "Name" text COLLATE "C" NOT NULL, PRIMARY KEY ("TenantId", "Id"));
CREATE TABLE "TnOrder" ("TenantId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnOrder_TenantId_Customer" FOREIGN KEY ("TenantId", "Customer") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE TABLE "TnPassport" ("TenantId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer NOT NULL, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_TnPassport_TenantId_Customer" FOREIGN KEY ("TenantId", "Customer") REFERENCES "TnCustomer" ("TenantId", "Id"));
CREATE TABLE "TnCustomerTags" ("TenantId" uuid NOT NULL, "TnCustomer" integer NOT NULL, "TnTag" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("TenantId", "TnCustomer", "TnTag"), CONSTRAINT "fk_TnCustomerTags_TenantId_TnCustomer" FOREIGN KEY ("TenantId", "TnCustomer") REFERENCES "TnCustomer" ("TenantId", "Id"), CONSTRAINT "fk_TnCustomerTags_TenantId_TnTag" FOREIGN KEY ("TenantId", "TnTag") REFERENCES "TnTag" ("TenantId", "Id"));
CREATE TABLE "spo_sequence" ("TenantId" uuid NOT NULL, "entity_id" uuid NOT NULL, "field_no" integer NOT NULL, "series_key" character varying(432) COLLATE "C" NOT NULL, "next_value" bigint NOT NULL, PRIMARY KEY ("TenantId", "entity_id", "field_no", "series_key"));
CREATE INDEX "ix_TnCustomer_TenantId_Parent" ON "TnCustomer" ("TenantId", "Parent");
CREATE UNIQUE INDEX "ux_TnCustomer_TenantId_Code" ON "TnCustomer" ("TenantId", "Code");
CREATE INDEX "ix_TnOrder_TenantId_Customer" ON "TnOrder" ("TenantId", "Customer");
CREATE UNIQUE INDEX "ux_TnOrder_TenantId_Number" ON "TnOrder" ("TenantId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_TnPassport_TenantId_Customer" ON "TnPassport" ("TenantId", "Customer");
CREATE INDEX "ix_TnCustomerTags_TenantId_TnTag" ON "TnCustomerTags" ("TenantId", "TnTag")
