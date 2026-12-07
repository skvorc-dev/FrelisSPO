CREATE COLLATION IF NOT EXISTS "spo_hr_hr" (provider = icu, locale = 'hr-HR', deterministic = true)
CREATE COLLATION IF NOT EXISTS "spo_hr_hr_ci" (provider = icu, locale = 'hr-HR-u-ks-level2', deterministic = false)
CREATE COLLATION IF NOT EXISTS "spo_unicode" (provider = icu, locale = 'und', deterministic = true)
CREATE TABLE "Word" ("Id" integer NOT NULL, "Word" character varying(100) COLLATE "spo_hr_hr" NOT NULL, "Code" character varying(100) COLLATE "spo_hr_hr_ci" NOT NULL, "Title" text COLLATE "spo_unicode", "Plain" text COLLATE "C", PRIMARY KEY ("Id"))
