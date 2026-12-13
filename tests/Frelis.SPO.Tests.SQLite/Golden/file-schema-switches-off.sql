CREATE TABLE "spo_file" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "spo_type" BLOB NOT NULL, "FileName" TEXT NOT NULL, "MimeType" TEXT NOT NULL, "Size" INTEGER NOT NULL, "Sha256" BLOB NOT NULL, "Store" TEXT NOT NULL, "OwnerType" BLOB NOT NULL, "OwnerId" TEXT NOT NULL, "OwnerField" INTEGER NOT NULL, "spo_protected_name" BLOB, "spo_content_id" BLOB, "spo_detected_type" TEXT, PRIMARY KEY ("Id"));
CREATE INDEX "ix_spo_file_spo_type" ON "spo_file" ("spo_type");
CREATE UNIQUE INDEX "ux_spo_file_OwnerType_OwnerId_OwnerField" ON "spo_file" ("OwnerType", "OwnerId", "OwnerField");
CREATE INDEX "ix_spo_file_spo_content_id" ON "spo_file" ("spo_content_id");
CREATE TABLE "spo_image" ("Id" BLOB NOT NULL, "CreatedAt" INTEGER NOT NULL, "ModifiedAt" INTEGER NOT NULL, "CreatedBy" TEXT, "ModifiedBy" TEXT, "spo_type" BLOB NOT NULL, "FileName" TEXT NOT NULL, "MimeType" TEXT NOT NULL, "Size" INTEGER NOT NULL, "Sha256" BLOB NOT NULL, "Store" TEXT NOT NULL, "OwnerType" BLOB NOT NULL, "OwnerId" TEXT NOT NULL, "OwnerField" INTEGER NOT NULL, "Width" INTEGER, "Height" INTEGER, "spo_protected_name" BLOB, "spo_content_id" BLOB, "spo_detected_type" TEXT, PRIMARY KEY ("Id"));
CREATE INDEX "ix_spo_image_spo_type" ON "spo_image" ("spo_type");
CREATE UNIQUE INDEX "ux_spo_image_OwnerType_OwnerId_OwnerField" ON "spo_image" ("OwnerType", "OwnerId", "OwnerField");
CREATE INDEX "ix_spo_image_spo_content_id" ON "spo_image" ("spo_content_id")
