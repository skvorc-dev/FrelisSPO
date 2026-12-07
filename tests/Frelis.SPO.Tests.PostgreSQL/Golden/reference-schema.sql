CREATE TABLE "Order" ("Id" uuid NOT NULL, "Customer" uuid NOT NULL, "Region" text COLLATE "C", "Rank" integer, "Ledger" bigint, PRIMARY KEY ("Id"), CONSTRAINT "fk_Order_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"), CONSTRAINT "fk_Order_Region" FOREIGN KEY ("Region") REFERENCES "Region" ("Id"), CONSTRAINT "fk_Order_Rank" FOREIGN KEY ("Rank") REFERENCES "Rank" ("Id"), CONSTRAINT "fk_Order_Ledger" FOREIGN KEY ("Ledger") REFERENCES "Ledger" ("Id"));
CREATE TABLE "Passport" ("Id" uuid NOT NULL, "Customer" uuid NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("Customer"), CONSTRAINT "fk_Passport_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE TABLE "Licence" ("Id" uuid NOT NULL, "Customer" uuid NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_Licence_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE TABLE "Tagged" ("Id" character varying(20) COLLATE "C" NOT NULL, "Name" character varying(40) COLLATE "C" NOT NULL, "Body" character varying(5000) COLLATE "C", "Note" text COLLATE "C", PRIMARY KEY ("Id"));
CREATE TABLE "Profile" ("Id" uuid NOT NULL, "IsDeleted" boolean NOT NULL, "Customer" uuid, "Number" bigint, PRIMARY KEY ("Id"), CONSTRAINT "fk_Profile_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE INDEX "ix_Order_Customer" ON "Order" ("Customer");
CREATE INDEX "ix_Order_Region" ON "Order" ("Region");
CREATE INDEX "ix_Order_Rank" ON "Order" ("Rank");
CREATE INDEX "ix_Order_Ledger" ON "Order" ("Ledger");
CREATE UNIQUE INDEX "ux_Licence_Customer" ON "Licence" ("Customer");
CREATE UNIQUE INDEX "ux_Profile_Customer" ON "Profile" ("Customer") WHERE "IsDeleted" = false;
CREATE UNIQUE INDEX "ux_Profile_Number" ON "Profile" ("Number") WHERE "Number" IS NOT NULL AND "Number" <> 0;
CREATE INDEX "ix_Profile_Customer_Number" ON "Profile" ("Customer", "Number") WHERE "IsDeleted" = false
