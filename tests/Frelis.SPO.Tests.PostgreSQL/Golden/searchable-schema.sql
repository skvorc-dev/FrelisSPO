CREATE TABLE "Contact" ("TenantId" uuid NOT NULL, "Id" uuid NOT NULL, "Email" bytea, "Email__h" bytea, PRIMARY KEY ("TenantId", "Id"));
CREATE UNIQUE INDEX "ux_Contact_TenantId_Email__h" ON "Contact" ("TenantId", "Email__h")
