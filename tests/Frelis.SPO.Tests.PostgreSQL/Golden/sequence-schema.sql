CREATE TABLE "spo_sequence" ("entity_id" uuid NOT NULL, "field_no" integer NOT NULL, "series_key" character varying(440) COLLATE "C" NOT NULL, "next_value" bigint NOT NULL, PRIMARY KEY ("entity_id", "field_no", "series_key"));
CREATE TABLE "Receipt" ("Id" uuid NOT NULL, "Device" character varying(20) COLLATE "C" NOT NULL, "Year" integer NOT NULL, "Number" bigint NOT NULL, "Ticket" integer, PRIMARY KEY ("Id"));
CREATE UNIQUE INDEX "ux_Receipt_Device_Year_Number" ON "Receipt" ("Device", "Year", "Number") WHERE "Number" <> 0;
CREATE UNIQUE INDEX "ux_Receipt_Ticket" ON "Receipt" ("Ticket") WHERE "Ticket" IS NOT NULL AND "Ticket" <> 0
