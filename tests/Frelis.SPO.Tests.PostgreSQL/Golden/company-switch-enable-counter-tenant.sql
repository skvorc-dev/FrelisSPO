ALTER TABLE "spo_sequence" DROP CONSTRAINT "spo_sequence_pkey"
ALTER TABLE "spo_sequence" ADD COLUMN "CompanyId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'
ALTER TABLE "spo_sequence" ALTER COLUMN "CompanyId" DROP DEFAULT
ALTER TABLE "spo_sequence" ALTER COLUMN "series_key" TYPE character varying(424) COLLATE "C"
ALTER TABLE "spo_sequence" ADD CONSTRAINT "spo_sequence_pkey" PRIMARY KEY ("TenantId", "CompanyId", "entity_id", "field_no", "series_key")
