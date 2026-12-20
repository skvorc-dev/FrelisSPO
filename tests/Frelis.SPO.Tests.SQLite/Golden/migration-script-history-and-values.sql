BEGIN IMMEDIATE;
-- Migration application:2 operator's change (checksum checksum)
SELECT 'value''); DROP TABLE notes; --', '$value' /* $value */ -- $value
;
INSERT INTO "spo_migrations" ("stream", "version", "name", "kind", "adopted_from", "checksum", "model_hash", "additive", "state", "applied_at", "spo_version", "duration_ms") VALUES ('application', 2, 'operator''s change', 'migration', NULL, 'checksum', 'model', 1, 'applied', '1970-01-01T00:00:00.000000Z', 'test', 0);
COMMIT;
