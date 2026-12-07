CREATE TABLE "TnCustomer" ("Id" integer NOT NULL, "Code" character varying(20) COLLATE "C" NOT NULL, "Parent" integer, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnCustomer_Parent" FOREIGN KEY ("Parent") REFERENCES "TnCustomer" ("Id"));
CREATE TABLE "TnTag" ("Id" character varying(40) COLLATE "C" NOT NULL, "Name" text COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "TnOrder" ("Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnOrder_Customer" FOREIGN KEY ("Customer") REFERENCES "TnCustomer" ("Id"));
CREATE TABLE "TnPassport" ("Id" integer NOT NULL, "Customer" integer NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_TnPassport_Customer" FOREIGN KEY ("Customer") REFERENCES "TnCustomer" ("Id"));
CREATE TABLE "TnCustomerTags" ("TnCustomer" integer NOT NULL, "TnTag" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("TnCustomer", "TnTag"), CONSTRAINT "fk_TnCustomerTags_TnCustomer" FOREIGN KEY ("TnCustomer") REFERENCES "TnCustomer" ("Id"), CONSTRAINT "fk_TnCustomerTags_TnTag" FOREIGN KEY ("TnTag") REFERENCES "TnTag" ("Id"));
CREATE TABLE "spo_sequence" ("entity_id" uuid NOT NULL, "field_no" integer NOT NULL, "series_key" character varying(440) COLLATE "C" NOT NULL, "next_value" bigint NOT NULL, PRIMARY KEY ("entity_id", "field_no", "series_key"));
CREATE INDEX "ix_TnCustomer_Parent" ON "TnCustomer" ("Parent");
CREATE UNIQUE INDEX "ux_TnCustomer_Code" ON "TnCustomer" ("Code");
CREATE INDEX "ix_TnOrder_Customer" ON "TnOrder" ("Customer");
CREATE UNIQUE INDEX "ux_TnOrder_Number" ON "TnOrder" ("Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_TnPassport_Customer" ON "TnPassport" ("Customer");
CREATE INDEX "ix_TnCustomerTags_TnTag" ON "TnCustomerTags" ("TnTag")
