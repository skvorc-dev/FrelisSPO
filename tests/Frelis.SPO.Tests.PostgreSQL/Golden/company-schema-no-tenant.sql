CREATE TABLE "CoCustomer" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Code" character varying(20) COLLATE "C" NOT NULL, "Parent" integer, "Country" integer, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoCustomer_CompanyId_Parent" FOREIGN KEY ("CompanyId", "Parent") REFERENCES "CoCustomer" ("CompanyId", "Id"));
CREATE TABLE "CoCountry" ("Id" integer NOT NULL, "Name" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "CoTag" ("CompanyId" uuid NOT NULL, "Id" character varying(40) COLLATE "C" NOT NULL, "Name" text COLLATE "C" NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"));
CREATE TABLE "CoOrder" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Customer" integer, "Number" bigint NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoOrder_CompanyId_Customer" FOREIGN KEY ("CompanyId", "Customer") REFERENCES "CoCustomer" ("CompanyId", "Id"));
CREATE TABLE "CoBranch" ("CompanyId" uuid NOT NULL, "Id" integer NOT NULL, "Country" integer NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("CompanyId", "Id"), CONSTRAINT "fk_CoBranch_Country" FOREIGN KEY ("Country") REFERENCES "CoCountry" ("Id"));
CREATE TABLE "CoCustomerTags" ("CompanyId" uuid NOT NULL, "CoCustomer" integer NOT NULL, "CoTag" character varying(40) COLLATE "C" NOT NULL, PRIMARY KEY ("CompanyId", "CoCustomer", "CoTag"), CONSTRAINT "fk_CoCustomerTags_CompanyId_CoCustomer" FOREIGN KEY ("CompanyId", "CoCustomer") REFERENCES "CoCustomer" ("CompanyId", "Id"), CONSTRAINT "fk_CoCustomerTags_CompanyId_CoTag" FOREIGN KEY ("CompanyId", "CoTag") REFERENCES "CoTag" ("CompanyId", "Id"));
CREATE TABLE "spo_sequence" ("CompanyId" uuid NOT NULL, "entity_id" uuid NOT NULL, "field_no" integer NOT NULL, "series_key" character varying(432) COLLATE "C" NOT NULL, "next_value" bigint NOT NULL, PRIMARY KEY ("CompanyId", "entity_id", "field_no", "series_key"));
ALTER TABLE "CoCustomer" ADD CONSTRAINT "fk_CoCustomer_Country" FOREIGN KEY ("Country") REFERENCES "CoCountry" ("Id");
CREATE INDEX "ix_CoCustomer_CompanyId_Parent" ON "CoCustomer" ("CompanyId", "Parent");
CREATE INDEX "ix_CoCustomer_Country" ON "CoCustomer" ("Country");
CREATE UNIQUE INDEX "ux_CoCustomer_CompanyId_Code" ON "CoCustomer" ("CompanyId", "Code");
CREATE INDEX "ix_CoOrder_CompanyId_Customer" ON "CoOrder" ("CompanyId", "Customer");
CREATE UNIQUE INDEX "ux_CoOrder_CompanyId_Number" ON "CoOrder" ("CompanyId", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_CoBranch_CompanyId_Country" ON "CoBranch" ("CompanyId", "Country");
CREATE INDEX "ix_CoCustomerTags_CompanyId_CoTag" ON "CoCustomerTags" ("CompanyId", "CoTag")
