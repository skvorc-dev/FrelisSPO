CREATE TABLE "spo_sequence" ("entity_id" BLOB NOT NULL, "field_no" INTEGER NOT NULL, "series_key" TEXT NOT NULL, "next_value" INTEGER NOT NULL, PRIMARY KEY ("entity_id", "field_no", "series_key"));
CREATE TABLE "Receipt" ("Id" BLOB NOT NULL, "Device" TEXT NOT NULL, "Year" INTEGER NOT NULL, "Number" INTEGER NOT NULL, "Ticket" INTEGER, PRIMARY KEY ("Id"));
CREATE UNIQUE INDEX "ux_Receipt_Device_Year_Number" ON "Receipt" ("Device", "Year", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_Receipt_Ticket" ON "Receipt" ("Ticket") WHERE "Ticket" IS NOT NULL AND "Ticket" <> 0
