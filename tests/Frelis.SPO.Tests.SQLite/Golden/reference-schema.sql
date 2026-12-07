CREATE TABLE "Order" ("Id" BLOB NOT NULL, "Customer" BLOB NOT NULL, "Region" TEXT, "Rank" INTEGER, "Ledger" INTEGER, PRIMARY KEY ("Id"), CONSTRAINT "fk_Order_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"), CONSTRAINT "fk_Order_Region" FOREIGN KEY ("Region") REFERENCES "Region" ("Id"), CONSTRAINT "fk_Order_Rank" FOREIGN KEY ("Rank") REFERENCES "Rank" ("Id"), CONSTRAINT "fk_Order_Ledger" FOREIGN KEY ("Ledger") REFERENCES "Ledger" ("Id"));
CREATE INDEX "ix_Order_Customer" ON "Order" ("Customer");
CREATE INDEX "ix_Order_Region" ON "Order" ("Region");
CREATE INDEX "ix_Order_Rank" ON "Order" ("Rank");
CREATE INDEX "ix_Order_Ledger" ON "Order" ("Ledger");
CREATE TABLE "Passport" ("Id" BLOB NOT NULL, "Customer" BLOB NOT NULL, PRIMARY KEY ("Id"), UNIQUE ("Customer"), CONSTRAINT "fk_Passport_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE TABLE "Licence" ("Id" BLOB NOT NULL, "Customer" BLOB NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_Licence_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE UNIQUE INDEX "ux_Licence_Customer" ON "Licence" ("Customer");
CREATE TABLE "Tagged" ("Id" TEXT NOT NULL, "Name" TEXT NOT NULL, "Body" TEXT, "Note" TEXT, PRIMARY KEY ("Id"));
CREATE TABLE "Profile" ("Id" BLOB NOT NULL, "IsDeleted" INTEGER NOT NULL, "Customer" BLOB, "Number" INTEGER, PRIMARY KEY ("Id"), CONSTRAINT "fk_Profile_Customer" FOREIGN KEY ("Customer") REFERENCES "Customer" ("Id"));
CREATE UNIQUE INDEX "ux_Profile_Customer" ON "Profile" ("Customer") WHERE "IsDeleted" = 0;
CREATE UNIQUE INDEX "ux_Profile_Number" ON "Profile" ("Number") WHERE "Number" IS NOT NULL AND "Number" <> 0;
CREATE INDEX "ix_Profile_Customer_Number" ON "Profile" ("Customer", "Number") WHERE "IsDeleted" = 0
