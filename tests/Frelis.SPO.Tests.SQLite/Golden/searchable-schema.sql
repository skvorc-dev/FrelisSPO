CREATE TABLE "Contact" ("TenantId" BLOB NOT NULL, "Id" BLOB NOT NULL, "Email" BLOB, "Email__h" BLOB, PRIMARY KEY ("TenantId", "Id"));
CREATE UNIQUE INDEX "ux_Contact_TenantId_Email__h" ON "Contact" ("TenantId", "Email__h")
