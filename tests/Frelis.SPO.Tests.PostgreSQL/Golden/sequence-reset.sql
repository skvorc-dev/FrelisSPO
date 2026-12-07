DO $spo$ BEGIN IF to_regclass('"app_spo_sequence"') IS NOT NULL THEN DELETE FROM "app_spo_sequence" WHERE "entity_id" = '8e3a4b52-3c4d-4e6f-a071-7b8c9d0e1f01' AND "field_no" = 4; END IF; END $spo$
