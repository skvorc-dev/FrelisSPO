CREATE TABLE "HdDocument" ("TenantId" BLOB NOT NULL, "Id" BLOB NOT NULL, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "IsDeleted" INTEGER NOT NULL, "DeletedAt" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "DeletedBy" TEXT, "spo_type" BLOB NOT NULL, "Number" TEXT NOT NULL, "Total" INTEGER, PRIMARY KEY ("TenantId", "Id"));
CREATE INDEX "ix_HdDocument_TenantId_spo_type" ON "HdDocument" ("TenantId", "spo_type");
CREATE TABLE "HdCreditNote" ("TenantId" BLOB NOT NULL, "Id" BLOB NOT NULL, "Reason" TEXT NOT NULL, "Share" INTEGER, PRIMARY KEY ("TenantId", "Id"), CONSTRAINT "fk_HdCreditNote_TenantId_Id" FOREIGN KEY ("TenantId", "Id") REFERENCES "HdDocument" ("TenantId", "Id"));
CREATE TABLE "HdMemo" ("TenantId" BLOB NOT NULL, "Id" BLOB NOT NULL, "Text" TEXT NOT NULL, PRIMARY KEY ("TenantId", "Id"));
CREATE TABLE "spo_types" ("type_id" BLOB NOT NULL, "name" TEXT NOT NULL, "class" TEXT NOT NULL, "root" TEXT NOT NULL, PRIMARY KEY ("type_id"))
