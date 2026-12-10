CREATE TABLE "LtAsset" ("Id" uuid NOT NULL, "Kind" integer, "Code" text COLLATE "C" NOT NULL, "Wheels" integer, PRIMARY KEY ("Id"));
CREATE TABLE "LtBuilding" ("Id" uuid NOT NULL, "Floors" integer, PRIMARY KEY ("Id"), CONSTRAINT "fk_LtBuilding_Id" FOREIGN KEY ("Id") REFERENCES "LtAsset" ("Id"))
