CREATE TABLE "InvoiceTags" ("Invoice" uuid NOT NULL, "Tag" integer NOT NULL, PRIMARY KEY ("Invoice", "Tag"), CONSTRAINT "fk_InvoiceTags_Invoice" FOREIGN KEY ("Invoice") REFERENCES "Invoice" ("Id"), CONSTRAINT "fk_InvoiceTags_Tag" FOREIGN KEY ("Tag") REFERENCES "Tag" ("Id"));
CREATE INDEX "ix_InvoiceTags_Tag" ON "InvoiceTags" ("Tag")
