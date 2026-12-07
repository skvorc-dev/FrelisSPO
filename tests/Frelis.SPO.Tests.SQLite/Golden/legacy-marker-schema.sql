CREATE TABLE "LmFolder" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER, "ModifiedAt" INTEGER, "DeletedMark" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "Code" TEXT NOT NULL, PRIMARY KEY ("Id"));
CREATE UNIQUE INDEX "ux_LmFolder_Code" ON "LmFolder" ("Code") WHERE "DeletedMark" IS NULL;
CREATE TABLE "LmPage" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER, "ModifiedAt" INTEGER, "DeletedMark" INTEGER, "Version" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "Folder" BLOB, "Number" INTEGER NOT NULL, PRIMARY KEY ("Id"), CONSTRAINT "fk_LmPage_Folder" FOREIGN KEY ("Folder") REFERENCES "LmFolder" ("Id"));
CREATE INDEX "ix_LmPage_Folder" ON "LmPage" ("Folder")
