ALTER TABLE "spo_sequence" DROP CONSTRAINT "spo_sequence_pkey"
ALTER TABLE "spo_sequence" DROP COLUMN "CompanyId"
ALTER TABLE "spo_sequence" ALTER COLUMN "series_key" TYPE character varying(432) COLLATE "C"
ALTER TABLE "spo_sequence" ADD CONSTRAINT "spo_sequence_pkey" PRIMARY KEY ("TenantId", "entity_id", "field_no", "series_key")
