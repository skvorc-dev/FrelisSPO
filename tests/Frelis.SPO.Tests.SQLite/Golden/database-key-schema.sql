CREATE TABLE "DkOrder" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "IsDeleted" INTEGER NOT NULL, "DeletedAt" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "DeletedBy" TEXT, "Code" TEXT NOT NULL);
CREATE TABLE "DkLine" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Order" INTEGER, CONSTRAINT "fk_DkLine_Order" FOREIGN KEY ("Order") REFERENCES "DkOrder" ("Id"));
CREATE INDEX "ix_DkLine_Order" ON "DkLine" ("Order");
CREATE TABLE "DkTag" ("Id" INTEGER NOT NULL, PRIMARY KEY ("Id"));
CREATE TABLE "DkParty" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "IsDeleted" INTEGER NOT NULL, "DeletedAt" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "DeletedBy" TEXT, "spo_type" BLOB NOT NULL, "Name" TEXT NOT NULL);
CREATE INDEX "ix_DkParty_spo_type" ON "DkParty" ("spo_type");
CREATE TABLE "DkPerson" ("Id" INTEGER NOT NULL, "Title" TEXT, PRIMARY KEY ("Id"), CONSTRAINT "fk_DkPerson_Id" FOREIGN KEY ("Id") REFERENCES "DkParty" ("Id"));
CREATE TABLE "DkOrderTags" ("DkOrder" INTEGER NOT NULL, "DkTag" INTEGER NOT NULL, PRIMARY KEY ("DkOrder", "DkTag"), CONSTRAINT "fk_DkOrderTags_DkOrder" FOREIGN KEY ("DkOrder") REFERENCES "DkOrder" ("Id"), CONSTRAINT "fk_DkOrderTags_DkTag" FOREIGN KEY ("DkTag") REFERENCES "DkTag" ("Id"));
CREATE INDEX "ix_DkOrderTags_DkTag" ON "DkOrderTags" ("DkTag");
CREATE TABLE "spo_types" ("type_id" BLOB NOT NULL, "name" TEXT NOT NULL, "class" TEXT NOT NULL, "root" TEXT NOT NULL, PRIMARY KEY ("type_id"))
