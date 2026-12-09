CREATE TABLE "DvItem" ("Id" uuid NOT NULL, "Name" character varying(40) COLLATE "C" NOT NULL, "Number" integer NOT NULL, "Stamp" character varying(20) COLLATE "C", "Doubled" integer, "Touched" integer NOT NULL, PRIMARY KEY ("Id"))
INSERT INTO "DvItem" ("Id", "Name", "Number") VALUES (@p0, @p1, @p2)
