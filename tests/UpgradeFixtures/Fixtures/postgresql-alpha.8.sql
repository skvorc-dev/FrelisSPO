--
-- PostgreSQL database dump
--



SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

--
-- Name: public; Type: SCHEMA; Schema: -; Owner: -
--



--
-- Name: SCHEMA "public"; Type: COMMENT; Schema: -; Owner: -
--



--
-- Name: spo_audit_guard_fn(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION "public"."spo_audit_guard_fn"() RETURNS "trigger"
    LANGUAGE "plpgsql"
    AS $$
BEGIN
    IF current_setting('spo.audit_purge', true) = 'on' THEN
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
END;
$$;


--
-- Name: spo_audit_seq_guard_fn(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION "public"."spo_audit_seq_guard_fn"() RETURNS "trigger"
    LANGUAGE "plpgsql"
    AS $$
BEGIN
    IF current_setting('spo.audit_purge', true) = 'on' THEN
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' AND OLD.seq IS NULL AND NEW.seq IS NOT NULL
        AND to_jsonb(NEW) - 'seq' = to_jsonb(OLD) - 'seq' THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'Audit table % is append-only (SPO1381)', TG_TABLE_NAME;
END;
$$;


SET default_tablespace = '';

SET default_table_access_method = "heap";

--
-- Name: UpgradeLabel; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."UpgradeLabel" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "IsDeleted" boolean NOT NULL,
    "DeletedAt" timestamp with time zone,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "DeletedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Name" character varying(80) NOT NULL COLLATE "pg_catalog"."C"
);


--
-- Name: UpgradeRecord; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."UpgradeRecord" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "IsDeleted" boolean NOT NULL,
    "DeletedAt" timestamp with time zone,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "DeletedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Name" character varying(80) NOT NULL COLLATE "pg_catalog"."C",
    "Reference" "bytea" NOT NULL,
    "Number" bigint NOT NULL,
    "Document" "uuid"
);


--
-- Name: UpgradeRecordLabels; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."UpgradeRecordLabels" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "UpgradeLabel" "uuid" NOT NULL,
    "UpgradeRecord" "uuid" NOT NULL
);


--
-- Name: spo_access_rule; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_access_rule" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Role" "uuid" NOT NULL,
    "EntityId" "uuid" NOT NULL,
    "Operations" integer NOT NULL,
    "Criteria" "text" COLLATE "pg_catalog"."C"
);


--
-- Name: spo_audit; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_audit" (
    "tenant_id" "uuid" NOT NULL,
    "id" "uuid" NOT NULL,
    "company_id" "uuid",
    "seq" bigint,
    "occurred_at" timestamp with time zone NOT NULL,
    "actor_id" "uuid",
    "actor" character varying(250) NOT NULL COLLATE "pg_catalog"."C",
    "on_behalf_id" "uuid",
    "on_behalf" character varying(250) COLLATE "pg_catalog"."C",
    "kind" integer NOT NULL,
    "entity_id" "uuid",
    "entity_name" character varying(200) COLLATE "pg_catalog"."C",
    "entity_key" character varying(400) COLLATE "pg_catalog"."C",
    "row_version" bigint,
    "related_entity_id" "uuid",
    "related_entity_key" character varying(400) COLLATE "pg_catalog"."C",
    "entry_hash" "bytea",
    "transaction_id" "uuid" NOT NULL,
    "correlation_id" character varying(200) COLLATE "pg_catalog"."C",
    "causation_id" character varying(200) COLLATE "pg_catalog"."C",
    "reason" character varying(1000) COLLATE "pg_catalog"."C",
    "client_info" character varying(500) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_audit_seal; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_audit_seal" (
    "tenant_id" "uuid" NOT NULL,
    "id" "uuid" NOT NULL,
    "seal_number" bigint NOT NULL,
    "from_seq" bigint NOT NULL,
    "to_seq" bigint NOT NULL,
    "sealed_at" timestamp with time zone NOT NULL,
    "entries_hash" "bytea" NOT NULL,
    "previous_seal_hash" "bytea",
    "seal_hash" "bytea" NOT NULL,
    "key_id" "uuid" NOT NULL,
    "kind" integer NOT NULL
);


--
-- Name: spo_audit_value; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_audit_value" (
    "tenant_id" "uuid" NOT NULL,
    "id" "uuid" NOT NULL,
    "audit_id" "uuid" NOT NULL,
    "field_number" integer NOT NULL,
    "field_name" character varying(200) NOT NULL COLLATE "pg_catalog"."C",
    "treatment" integer NOT NULL,
    "old_value" "text" COLLATE "pg_catalog"."C",
    "new_value" "text" COLLATE "pg_catalog"."C",
    "old_hint" character varying(200) COLLATE "pg_catalog"."C",
    "new_hint" character varying(200) COLLATE "pg_catalog"."C",
    "key_id" "uuid"
);


--
-- Name: spo_file; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_file" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "IsDeleted" boolean NOT NULL,
    "DeletedAt" timestamp with time zone,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "DeletedBy" character varying(250) COLLATE "pg_catalog"."C",
    "spo_type" "uuid" NOT NULL,
    "FileName" character varying(255) NOT NULL COLLATE "pg_catalog"."C",
    "MimeType" character varying(127) NOT NULL COLLATE "pg_catalog"."C",
    "Size" bigint NOT NULL,
    "Sha256" "bytea" NOT NULL,
    "Store" character varying(64) NOT NULL COLLATE "pg_catalog"."C",
    "OwnerType" "uuid" NOT NULL,
    "OwnerId" character varying(450) NOT NULL COLLATE "pg_catalog"."C",
    "OwnerField" integer NOT NULL,
    "spo_protected_name" "bytea",
    "spo_content_id" "uuid",
    "spo_detected_type" character varying(127) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_file_content; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_file_content" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "FileId" "uuid" NOT NULL,
    "Seq" integer NOT NULL,
    "Data" "bytea" NOT NULL
);


--
-- Name: spo_image; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_image" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "IsDeleted" boolean NOT NULL,
    "DeletedAt" timestamp with time zone,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "DeletedBy" character varying(250) COLLATE "pg_catalog"."C",
    "spo_type" "uuid" NOT NULL,
    "FileName" character varying(255) NOT NULL COLLATE "pg_catalog"."C",
    "MimeType" character varying(127) NOT NULL COLLATE "pg_catalog"."C",
    "Size" bigint NOT NULL,
    "Sha256" "bytea" NOT NULL,
    "Store" character varying(64) NOT NULL COLLATE "pg_catalog"."C",
    "OwnerType" "uuid" NOT NULL,
    "OwnerId" character varying(450) NOT NULL COLLATE "pg_catalog"."C",
    "OwnerField" integer NOT NULL,
    "Width" integer,
    "Height" integer,
    "spo_protected_name" "bytea",
    "spo_content_id" "uuid",
    "spo_detected_type" character varying(127) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_image_content; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_image_content" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "FileId" "uuid" NOT NULL,
    "Seq" integer NOT NULL,
    "Data" "bytea" NOT NULL
);


--
-- Name: spo_keys; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_keys" (
    "tenant_id" "uuid" NOT NULL,
    "key_id" "uuid" NOT NULL,
    "kind" integer NOT NULL,
    "owner" character varying(500) NOT NULL COLLATE "pg_catalog"."C",
    "parent_id" "uuid" NOT NULL,
    "wrapped" "bytea",
    "state" integer NOT NULL,
    "created" timestamp with time zone NOT NULL,
    "destroyed_at" timestamp with time zone,
    "reason" character varying(1000) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_member_grant; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_member_grant" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Role" "uuid" NOT NULL,
    "EntityId" "uuid" NOT NULL,
    "FieldNumber" integer NOT NULL,
    "Operations" integer NOT NULL
);


--
-- Name: spo_migrations; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_migrations" (
    "stream" "text" NOT NULL COLLATE "pg_catalog"."C",
    "version" bigint NOT NULL,
    "name" "text" NOT NULL COLLATE "pg_catalog"."C",
    "kind" "text" NOT NULL COLLATE "pg_catalog"."C",
    "adopted_from" "text" COLLATE "pg_catalog"."C",
    "checksum" "text" NOT NULL COLLATE "pg_catalog"."C",
    "model_hash" "text" NOT NULL COLLATE "pg_catalog"."C",
    "additive" boolean NOT NULL,
    "state" "text" NOT NULL COLLATE "pg_catalog"."C",
    "applied_at" "text" NOT NULL COLLATE "pg_catalog"."C",
    "spo_version" "text" NOT NULL COLLATE "pg_catalog"."C",
    "duration_ms" bigint NOT NULL
);


--
-- Name: spo_operation_grant; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_operation_grant" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Role" "uuid" NOT NULL,
    "Operation" character varying(128) NOT NULL COLLATE "pg_catalog"."C"
);


--
-- Name: spo_protected_field; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_protected_field" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "EntityId" "uuid" NOT NULL,
    "FieldNumber" integer NOT NULL
);


--
-- Name: spo_retention_policy; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_retention_policy" (
    "id" "uuid" NOT NULL,
    "tenant_id" "uuid" NOT NULL,
    "company_id" "uuid" NOT NULL,
    "purpose" character varying(64) NOT NULL COLLATE "pg_catalog"."C",
    "retention" character varying(32) COLLATE "pg_catalog"."C",
    "legal_basis" integer,
    "law_reference" character varying(500) COLLATE "pg_catalog"."C",
    "valid_from" "date" NOT NULL,
    "created_at" timestamp with time zone NOT NULL,
    "created_by" character varying(200) COLLATE "pg_catalog"."C",
    "reason" character varying(200) NOT NULL COLLATE "pg_catalog"."C",
    "backdate_reason" character varying(200) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_role; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_role" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Name" character varying(250) NOT NULL COLLATE "pg_catalog"."C",
    "IsAdministrative" boolean NOT NULL,
    "IsCodeDefined" boolean NOT NULL,
    "CodeHash" character varying(64) COLLATE "pg_catalog"."C"
);


--
-- Name: spo_role_implies; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_role_implies" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Role" "uuid" NOT NULL,
    "ImpliedRole" "uuid" NOT NULL
);


--
-- Name: spo_security_settings; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_security_settings" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Tenant" "uuid" NOT NULL,
    "PasswordMinimumLength" integer,
    "PasswordMaximumLength" integer,
    "PasswordRequireUppercase" boolean,
    "PasswordRequireLowercase" boolean,
    "PasswordRequireDigit" boolean,
    "PasswordRequireSymbol" boolean,
    "MfaRequirement" integer,
    "ExternalLoginSatisfiesMfa" boolean
);


--
-- Name: spo_security_version; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_security_version" (
    "TenantId" "uuid" NOT NULL,
    "Id" "uuid" NOT NULL,
    "CreatedAt" timestamp with time zone NOT NULL,
    "ModifiedAt" timestamp with time zone NOT NULL,
    "Version" bigint NOT NULL,
    "CreatedBy" character varying(250) COLLATE "pg_catalog"."C",
    "ModifiedBy" character varying(250) COLLATE "pg_catalog"."C",
    "Tenant" "uuid" NOT NULL,
    "Counter" bigint NOT NULL
);


--
-- Name: spo_sequence; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_sequence" (
    "TenantId" "uuid" NOT NULL,
    "CompanyId" "uuid" NOT NULL,
    "entity_id" "uuid" NOT NULL,
    "field_no" integer NOT NULL,
    "series_key" character varying(424) NOT NULL COLLATE "pg_catalog"."C",
    "next_value" bigint NOT NULL
);


--
-- Name: spo_subject_state; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_subject_state" (
    "tenant_id" "uuid" NOT NULL,
    "company_id" "uuid" NOT NULL,
    "entity_id" "uuid" NOT NULL,
    "subject_key" character varying(200) NOT NULL COLLATE "pg_catalog"."C",
    "state" integer NOT NULL,
    "changed_at" timestamp with time zone NOT NULL,
    "changed_by" character varying(200) COLLATE "pg_catalog"."C",
    "reason" character varying(200) NOT NULL COLLATE "pg_catalog"."C",
    "state_version" bigint NOT NULL
);


--
-- Name: spo_tenant_keys; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_tenant_keys" (
    "tenant_id" "uuid" NOT NULL,
    "root_form" integer NOT NULL,
    "root_key" "bytea",
    "keys_version" bigint NOT NULL,
    "created" timestamp with time zone NOT NULL
);


--
-- Name: spo_types; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE "public"."spo_types" (
    "type_id" "uuid" NOT NULL,
    "name" character varying(256) NOT NULL COLLATE "pg_catalog"."C",
    "class" character varying(512) NOT NULL COLLATE "pg_catalog"."C",
    "root" character varying(256) NOT NULL COLLATE "pg_catalog"."C"
);


--
-- Data for Name: UpgradeLabel; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeLabel" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2026-12-27 13:35:10.567076+01', '2026-12-27 13:35:10.567076+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, 'historic label');


--
-- Data for Name: UpgradeRecord; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024985', '2026-12-27 13:35:10.567076+01', '2026-12-27 13:35:10.567076+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, 'historic record', '\x0101a2b77f6af070cc9c509991880231cf8668202cbe4d774aa1fe75bcdcc8a0cecd7a5af1ecfe9acee21438181c5fd0bd32f333dddedb60ed9625b54219ec8481cc4774830e83c1622d8f6d3dc2aaae5420bf27f960424d14be533d898f8b3d6c80acb7d55dadb5a311afc34e', 1, '01a2b77f-6a63-74b8-a594-6abe28f6d7f8');
INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024986', '2026-12-27 13:35:10.567076+01', '2026-12-27 13:35:10.781855+01', true, '2026-12-27 13:35:10.781855+01', 2, 'fixture writer', 'fixture writer', 'fixture writer', 'historic deleted record', '\x0101a2b77f6af070cc9c509991880231cf2f535a6f77625c98b90938eaed4561bbfcd51e84172da9d8e81929d66f489e6acbc29c6d09682a1488d6a7d6816b429de5252070eb53e7281c9f9f9ddfe62e118525614b530bb74cf0216f5c', 2, NULL);


--
-- Data for Name: UpgradeRecordLabels; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecordLabels" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2e9caf87-c10b-41fd-a265-d84942024985');


--
-- Data for Name: spo_access_rule; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6904-7039-8655-505e982075db', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, '01a2b77f-68ca-7610-951b-c49c2596c048', '2e9caf87-c10b-41fd-a265-d84942024981', 1, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-690e-7257-bf8f-e180086b8dc0', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', '2e9caf87-c10b-41fd-a265-d84942024981', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-690e-7617-98a9-346e213f895c', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', '2e9caf87-c10b-41fd-a265-d84942024982', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-690e-77ad-b638-d6ef7bbd1547', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 127, NULL);


--
-- Data for Name: spo_audit; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6868-771e-aaf3-1c379081fda8', NULL, 1, '2026-12-27 13:35:10.056145+01', NULL, 'system:security seed', NULL, NULL, 1, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2b77f-66a1-73dc-83ab-02421ee6d03e', 1, NULL, NULL, '\x854f08a0fa3a2101b95c29e6c92c56bf6cde3ac3e8560227979e391602ec1899', '01a2b77f-6868-771d-bd05-894bedac4eca', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-75fb-b998-51c0d5c1a840', NULL, 2, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2b77f-68ca-7610-951b-c49c2596c048', 1, NULL, NULL, '\xadf5ff16f95fe0c156d034dbc1359525bf835068467fc736da5ee3a3fe9665d4', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76d7-bf93-c9fdd2dcf7b7', NULL, 3, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2b77f-68d0-713c-8c61-89dec50e8f4c', 1, NULL, NULL, '\xc9f35407683439c77bc20ba71bfad6036dccb12959108e32fb5bb0714ad028be', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76db-bdf4-8dbefcba2488', NULL, 4, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-6904-7039-8655-505e982075db', 1, NULL, NULL, '\xe2e9df7412b93013289d992f950f4d3cb34cf45cee61bb50513381e9e8455177', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76df-8d4b-68a37dd0b83e', NULL, 5, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-690e-7257-bf8f-e180086b8dc0', 1, NULL, NULL, '\x0463b9f1905c292e697e53cc02a1e58bee60ae91657977dfc2eed94ca3a70afd', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773d-aa76-be3d346d00f0', NULL, 6, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-690e-7617-98a9-346e213f895c', 1, NULL, NULL, '\x89480c5f7992cf1f49521690715d35575b647109f4bffb8cd423d0bc89bd80f6', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-775c-8e80-1bb1e1458c56', NULL, 7, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-690e-77ad-b638-d6ef7bbd1547', 1, NULL, NULL, '\xd811fd97e4fdfcdfd3dedb392cc3cbd1562565fc7ae70fe47f7501066b1e46d1', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-7760-8764-6a8f0b95b71d', NULL, 8, '2026-12-27 13:35:10.393809+01', NULL, 'system:security seed', NULL, NULL, 2, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2b77f-66a1-73dc-83ab-02421ee6d03e', 2, NULL, NULL, '\x22eaca68b8655a774ccbf8a198c54487d6d7aa930b891acfa515facde8de6508', '01a2b77f-69b9-75fa-a993-342676d7cc53', '01a2b77f-69b9-75f9-8706-8d3c40ac966e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69d6-711e-8360-80d5412b4d03', NULL, 9, '2026-12-27 13:35:10.422011+01', NULL, 'system:security seed', NULL, NULL, 41, NULL, NULL, NULL, NULL, NULL, NULL, '\x5029ead7acd7a16c0e613380ad95e4af6e27d1a15e5e4972e9e51ed31736c2d0', '01a2b77f-69d6-7186-99d1-4bb0e31c92dd', NULL, NULL, 'SecuritySeed', NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7623-aa5d-03b376e011ea', '2e9caf87-c10b-41fd-a265-d84942024984', 10, '2026-12-27 13:35:10.757711+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 1, NULL, NULL, '\xcc41514526cc063a59a90ea985be9b5396cf2b77890d8874804f5af8d251920e', '01a2b77f-6b25-7622-b0fe-832ab05ef3ae', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7626-8086-808f06629319', '2e9caf87-c10b-41fd-a265-d84942024984', 11, '2026-12-27 13:35:10.757711+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024982', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeLabel', '2e9caf87-c10b-41fd-a265-d84942024987', 1, NULL, NULL, '\x012a862f966ad1f364769f050746faaefbf7366b5afa473df22599f5e51a650f', '01a2b77f-6b25-7622-b0fe-832ab05ef3ae', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', '2e9caf87-c10b-41fd-a265-d84942024984', 12, '2026-12-27 13:35:10.757711+01', NULL, 'fixture writer', NULL, NULL, 1, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'Frelis.SPO.Abstractions.Files.SpoFile', '01a2b77f-6a63-74b8-a594-6abe28f6d7f8', 1, NULL, NULL, '\x210865d0967e1365b7c2e475c6e8d09a50a6c08fa888a36977a20e4d97d32b95', '01a2b77f-6b25-7622-b0fe-832ab05ef3ae', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7632-b402-6adf411f67c4', '2e9caf87-c10b-41fd-a265-d84942024984', 13, '2026-12-27 13:35:10.757711+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024985', 1, NULL, NULL, '\xce3781dbf0fbd8dd3076375dc808130fa94dfb639487ab06659a15e10e5bb387', '01a2b77f-6b25-7622-b0fe-832ab05ef3ae', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-77ad-b151-4cb427d5a796', '2e9caf87-c10b-41fd-a265-d84942024984', 14, '2026-12-27 13:35:10.757711+01', NULL, 'fixture writer', NULL, NULL, 7, '2e9caf87-c10b-41fd-a265-d84942024982', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeLabel', '2e9caf87-c10b-41fd-a265-d84942024987', NULL, '2e9caf87-c10b-41fd-a265-d84942024981', '2e9caf87-c10b-41fd-a265-d84942024985', '\x5b3415beae29f504e001bc41a5ab2ca868c66580cf56609205a5c05911f0cbe3', '01a2b77f-6b25-7622-b0fe-832ab05ef3ae', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b5f-772d-b166-28b7b9cc0464', '2e9caf87-c10b-41fd-a265-d84942024984', 15, '2026-12-27 13:35:10.815549+01', NULL, 'fixture writer', NULL, NULL, 3, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 2, NULL, NULL, '\xdd2ce84274379539e5e7b4648f36b45f17ce100499c5b2501666c37fc0744b48', '01a2b77f-6b5f-7046-8fa9-29eae4068a47', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6ba8-716e-9228-3317edf9fd3f', NULL, NULL, '2026-12-27 13:35:10.888074+01', NULL, 'system:seal upgrade fixture', NULL, NULL, 18, NULL, NULL, NULL, NULL, NULL, NULL, '\x2b022ee1b28fadbe0f501a452c3139af204a70777eb91419ed80f330a07e9406', '01a2b77f-6ba8-729a-8a8e-f4c4bd382331', NULL, NULL, 'OK seals=1 entries=15', NULL);


--
-- Data for Name: spo_audit_seal; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_seal" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b88-7706-aeb8-0a6a04732d88', 1, 1, 15, '2026-12-27 13:35:10.836635+01', '\x95848fc058bcce96d32695c28e27544ecd9762607a69a4dfd9fdfec6875e0f73', NULL, '\x1bd461e2829473a65a952b266df028fca121a0bef847de3b7564a7ec8a42bc45', '01a2b77f-6b88-7705-bcc1-803814f6942e', 1);


--
-- Data for Name: spo_audit_value; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6868-771f-8ea9-87386ca088db', '01a2b77f-6868-771e-aaf3-1c379081fda8', 1, 'Tenant', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6868-7720-9715-2106ab1128ca', '01a2b77f-6868-771e-aaf3-1c379081fda8', 2, 'Counter', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-75fc-83ae-262507e1352b', '01a2b77f-69b9-75fb-b998-51c0d5c1a840', 1, 'Name', 0, NULL, 'Fixture.Reader', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-75fd-8d9b-8130c028c0e0', '01a2b77f-69b9-75fb-b998-51c0d5c1a840', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76d6-bfd6-4df2dff041da', '01a2b77f-69b9-75fb-b998-51c0d5c1a840', 4, 'CodeHash', 0, NULL, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76d8-b02c-addc6dcefdf4', '01a2b77f-69b9-76d7-bf93-c9fdd2dcf7b7', 1, 'Name', 0, NULL, 'Fixture.Writer', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76d9-92ed-2f6b4bb99839', '01a2b77f-69b9-76d7-bf93-c9fdd2dcf7b7', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76da-8b7d-0edf2e5a0451', '01a2b77f-69b9-76d7-bf93-c9fdd2dcf7b7', 4, 'CodeHash', 0, NULL, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76dc-b4fb-f7efbea41f28', '01a2b77f-69b9-76db-bdf4-8dbefcba2488', 1, 'Role', 0, NULL, '01a2b77f-68ca-7610-951b-c49c2596c048', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76dd-b043-90754f8cd638', '01a2b77f-69b9-76db-bdf4-8dbefcba2488', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-76de-9286-2b8dc439e641', '01a2b77f-69b9-76db-bdf4-8dbefcba2488', 3, 'Operations', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773a-952a-1db1f1e8f1b9', '01a2b77f-69b9-76df-8d4b-68a37dd0b83e', 1, 'Role', 0, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773b-84b3-0ada4ef5ad62', '01a2b77f-69b9-76df-8d4b-68a37dd0b83e', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773c-b62e-8f2377ee79b1', '01a2b77f-69b9-76df-8d4b-68a37dd0b83e', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773e-937f-6ca98076053c', '01a2b77f-69b9-773d-aa76-be3d346d00f0', 1, 'Role', 0, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-773f-865f-3915eac2cda0', '01a2b77f-69b9-773d-aa76-be3d346d00f0', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024982', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-7740-af81-2186e431c135', '01a2b77f-69b9-773d-aa76-be3d346d00f0', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-775d-a9f4-699435d56b39', '01a2b77f-69b9-775c-8e80-1bb1e1458c56', 1, 'Role', 0, NULL, '01a2b77f-68d0-713c-8c61-89dec50e8f4c', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-775e-a926-08b40f3c1b0e', '01a2b77f-69b9-775c-8e80-1bb1e1458c56', 2, 'EntityId', 0, NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-775f-a880-3b0a481c8b4e', '01a2b77f-69b9-775c-8e80-1bb1e1458c56', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-69b9-7761-9cdb-139dad99ecf9', '01a2b77f-69b9-7760-8764-6a8f0b95b71d', 2, 'Counter', 0, '1', '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7624-afb4-d396a117fd94', '01a2b77f-6b25-7623-aa5d-03b376e011ea', 1, 'Name', 0, NULL, 'historic deleted record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7625-b4f4-3bbae0b7dfe4', '01a2b77f-6b25-7623-aa5d-03b376e011ea', 3, 'Number', 0, NULL, '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7627-90c1-9f2c1aa2be50', '01a2b77f-6b25-7626-8086-808f06629319', 1, 'Name', 0, NULL, 'historic label', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7629-a612-b3bda18d13ab', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 1, 'FileName', 0, NULL, 'document.txt', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762a-8a27-64ea746031f8', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 2, 'MimeType', 0, NULL, 'text/plain', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762b-be7c-90eb1602a2fe', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 3, 'Size', 0, NULL, '18', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762c-9d36-e2328779f7fb', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 4, 'Sha256', 4, NULL, '32:1c1218e4830f89ec55909c1229ee31bf5bc05e53093a7031e0d4d294e455aca4', NULL, NULL, '01a2b77f-6af0-70cc-9c50-9991880231cf');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762d-99b0-0b42b9817f7d', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 5, 'Store', 0, NULL, 'Database', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762e-8511-ab2fc0437fbd', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 6, 'OwnerType', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-762f-9fc7-10f34b27727b', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 7, 'OwnerId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024985', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7630-a751-2665772fe78d', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 8, 'OwnerField', 0, NULL, '4', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7631-8ca0-2632cead8792', '01a2b77f-6b25-7628-b4b3-8e429fb34e8a', 14, 'DetectedType', 6, NULL, NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7633-b732-22e9b670ab89', '01a2b77f-6b25-7632-b402-6adf411f67c4', 1, 'Name', 0, NULL, 'historic record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7680-b721-3b05b59dcee8', '01a2b77f-6b25-7632-b402-6adf411f67c4', 2, 'Reference', 2, NULL, 'AQGit39q8HDMnFCZkYgCMc+2L/mL/FDmLMJ/ZvSw7GWAeXTvVESVDWS6LvCJIZbGnfhOPublmWUDsjW/IpZwGp9yPshtEQookVoz+BjwFuen0SMqSLa9p+0AHXdtzA==', NULL, NULL, '01a2b77f-6af0-70cc-9c50-9991880231cf');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-7681-ba5f-009d2373c3e6', '01a2b77f-6b25-7632-b402-6adf411f67c4', 3, 'Number', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b25-76eb-8411-e929b4e24836', '01a2b77f-6b25-7632-b402-6adf411f67c4', 4, 'Document', 0, NULL, '01a2b77f-6a63-74b8-a594-6abe28f6d7f8', NULL, NULL, NULL);


--
-- Data for Name: spo_file; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-6a63-74b8-a594-6abe28f6d7f8', '2026-12-27 13:35:10.567076+01', '2026-12-27 13:35:10.567076+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'document.txt', 'text/plain', 18, '\x56629a18b9723ef8c6865a1c891d96527aa6be3f90e28feb25255737c46a3bc6', 'Database', '2e9caf87-c10b-41fd-a265-d84942024981', '2e9caf87-c10b-41fd-a265-d84942024985', 4, NULL, NULL, 'text/plain');


--
-- Data for Name: spo_file_content; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file_content" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-6b1d-769a-b6ca-04b2543c302c', '01a2b77f-6a63-74b8-a594-6abe28f6d7f8', 0, '\x686973746f72696320646f63756d656e740a');


--
-- Data for Name: spo_image; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_image_content; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_keys; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6aeb-7598-9a1a-5d1dcd72ee4f', 1, '2e9caf87-c10b-41fd-a265-d84942024984', '00000000-0000-0000-0000-000000000000', '\x0115e70336161f9652f46f2f576281734fa691c2aa454ba6536e4c7aa624118002980f817a2898fc17987af562867f18b36c08962b81637a5004e11edc', 1, '2026-12-27 13:35:10.699406+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6af0-70cc-9c50-9991880231cf', 2, '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-6aeb-7598-9a1a-5d1dcd72ee4f', '\x0110a24357dd22801a2a2b5850eaf070616a1916139d70c4873981dd1aaec79417450b174aa60c7ab0436cb96ec3464c1de475ab95ab6c0bd7256faa81', 1, '2026-12-27 13:35:10.704593+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-6b88-7705-bcc1-803814f6942e', 2, '', '00000000-0000-0000-0000-000000000000', '\x01c91f10d21fa878d86c3e5e156e9d6459d32ebdd9cb05712ef4a64daf1c2dbf655b8b993f8e37c05b76905c9df46125c4c4213693cb6145024a5b295e', 1, '2026-12-27 13:35:10.8564+01', NULL, NULL);


--
-- Data for Name: spo_member_grant; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_migrations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-personal-data', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-audit', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-tenant-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-types', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('app', 0, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:09.046586Z', '0.1.0.0', 0);


--
-- Data for Name: spo_operation_grant; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_protected_field; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_retention_policy; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_role; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-68ca-7610-951b-c49c2596c048', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, 'Fixture.Reader', false, true, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0');
INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-68d0-713c-8c61-89dec50e8f4c', '2026-12-27 13:35:10.244972+01', '2026-12-27 13:35:10.244972+01', 1, NULL, NULL, 'Fixture.Writer', false, true, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2');


--
-- Data for Name: spo_role_implies; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_settings; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_version; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_security_version" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-66a1-73dc-83ab-02421ee6d03e', '2026-12-27 13:35:09.945963+01', '2026-12-27 13:35:10.244972+01', 2, NULL, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', 2);


--
-- Data for Name: spo_sequence; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_sequence" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024981', 3, '', 3);


--
-- Data for Name: spo_subject_state; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_tenant_keys; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_types; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_types" VALUES ('01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'SpoFile', 'Frelis.SPO.Abstractions.Files.SpoFile', 'SpoFile');
INSERT INTO "public"."spo_types" VALUES ('01a241b9-bb00-7853-976c-a4c4bb8e7231', 'SpoImage', 'Frelis.SPO.Abstractions.Files.SpoImage', 'SpoImage');


--
-- Name: UpgradeLabel UpgradeLabel_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeLabel"
    ADD CONSTRAINT "UpgradeLabel_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: UpgradeLabel UpgradeLabel_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeLabel"
    ADD CONSTRAINT "UpgradeLabel_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: UpgradeRecordLabels UpgradeRecordLabels_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecordLabels"
    ADD CONSTRAINT "UpgradeRecordLabels_pkey" PRIMARY KEY ("TenantId", "CompanyId", "UpgradeLabel", "UpgradeRecord");


--
-- Name: UpgradeRecord UpgradeRecord_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecord"
    ADD CONSTRAINT "UpgradeRecord_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: UpgradeRecord UpgradeRecord_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecord"
    ADD CONSTRAINT "UpgradeRecord_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_access_rule spo_access_rule_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_access_rule"
    ADD CONSTRAINT "spo_access_rule_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_audit spo_audit_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_audit"
    ADD CONSTRAINT "spo_audit_pkey" PRIMARY KEY ("tenant_id", "id");


--
-- Name: spo_audit_seal spo_audit_seal_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_audit_seal"
    ADD CONSTRAINT "spo_audit_seal_pkey" PRIMARY KEY ("tenant_id", "id");


--
-- Name: spo_audit_value spo_audit_value_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_audit_value"
    ADD CONSTRAINT "spo_audit_value_pkey" PRIMARY KEY ("tenant_id", "id");


--
-- Name: spo_file spo_file_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_file"
    ADD CONSTRAINT "spo_file_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: spo_file_content spo_file_content_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_file_content"
    ADD CONSTRAINT "spo_file_content_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: spo_file_content spo_file_content_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_file_content"
    ADD CONSTRAINT "spo_file_content_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_file spo_file_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_file"
    ADD CONSTRAINT "spo_file_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_image spo_image_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_image"
    ADD CONSTRAINT "spo_image_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: spo_image_content spo_image_content_TenantId_CompanyId_Id_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_image_content"
    ADD CONSTRAINT "spo_image_content_TenantId_CompanyId_Id_key" UNIQUE ("TenantId", "CompanyId", "Id");


--
-- Name: spo_image_content spo_image_content_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_image_content"
    ADD CONSTRAINT "spo_image_content_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_image spo_image_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_image"
    ADD CONSTRAINT "spo_image_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_keys spo_keys_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_keys"
    ADD CONSTRAINT "spo_keys_pkey" PRIMARY KEY ("tenant_id", "key_id");


--
-- Name: spo_member_grant spo_member_grant_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_member_grant"
    ADD CONSTRAINT "spo_member_grant_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_migrations spo_migrations_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_migrations"
    ADD CONSTRAINT "spo_migrations_pkey" PRIMARY KEY ("stream", "version");


--
-- Name: spo_operation_grant spo_operation_grant_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_operation_grant"
    ADD CONSTRAINT "spo_operation_grant_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_protected_field spo_protected_field_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_protected_field"
    ADD CONSTRAINT "spo_protected_field_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_retention_policy spo_retention_policy_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_retention_policy"
    ADD CONSTRAINT "spo_retention_policy_pkey" PRIMARY KEY ("id");


--
-- Name: spo_role_implies spo_role_implies_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_role_implies"
    ADD CONSTRAINT "spo_role_implies_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_role spo_role_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_role"
    ADD CONSTRAINT "spo_role_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_security_settings spo_security_settings_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_security_settings"
    ADD CONSTRAINT "spo_security_settings_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_security_version spo_security_version_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_security_version"
    ADD CONSTRAINT "spo_security_version_pkey" PRIMARY KEY ("TenantId", "Id");


--
-- Name: spo_sequence spo_sequence_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_sequence"
    ADD CONSTRAINT "spo_sequence_pkey" PRIMARY KEY ("TenantId", "CompanyId", "entity_id", "field_no", "series_key");


--
-- Name: spo_subject_state spo_subject_state_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_subject_state"
    ADD CONSTRAINT "spo_subject_state_pkey" PRIMARY KEY ("tenant_id", "company_id", "entity_id", "subject_key");


--
-- Name: spo_tenant_keys spo_tenant_keys_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_tenant_keys"
    ADD CONSTRAINT "spo_tenant_keys_pkey" PRIMARY KEY ("tenant_id");


--
-- Name: spo_types spo_types_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_types"
    ADD CONSTRAINT "spo_types_pkey" PRIMARY KEY ("type_id");


--
-- Name: ix_UpgradeRecordLabels_TenantId_CompanyId_UpgradeRecord; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_UpgradeRecordLabels_TenantId_CompanyId_UpgradeRecord" ON "public"."UpgradeRecordLabels" USING "btree" ("TenantId", "CompanyId", "UpgradeRecord");


--
-- Name: ix_UpgradeRecord_TenantId_CompanyId_Document; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_UpgradeRecord_TenantId_CompanyId_Document" ON "public"."UpgradeRecord" USING "btree" ("TenantId", "CompanyId", "Document");


--
-- Name: ix_spo_access_rule_TenantId_Role; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_access_rule_TenantId_Role" ON "public"."spo_access_rule" USING "btree" ("TenantId", "Role");


--
-- Name: ix_spo_audit_tenant_id_actor_id_occurred_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_tenant_id_actor_id_occurred_at" ON "public"."spo_audit" USING "btree" ("tenant_id", "actor_id", "occurred_at");


--
-- Name: ix_spo_audit_tenant_id_entity_id_entity_key_occurred_at; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_tenant_id_entity_id_entity_key_occurred_at" ON "public"."spo_audit" USING "btree" ("tenant_id", "entity_id", "entity_key", "occurred_at");


--
-- Name: ix_spo_audit_tenant_id_related_entity_id_related_entit_db0e54be; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_tenant_id_related_entity_id_related_entit_db0e54be" ON "public"."spo_audit" USING "btree" ("tenant_id", "related_entity_id", "related_entity_key", "occurred_at");


--
-- Name: ix_spo_audit_tenant_id_seq; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_tenant_id_seq" ON "public"."spo_audit" USING "btree" ("tenant_id", "seq");


--
-- Name: ix_spo_audit_tenant_id_transaction_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_tenant_id_transaction_id" ON "public"."spo_audit" USING "btree" ("tenant_id", "transaction_id");


--
-- Name: ix_spo_audit_value_tenant_id_audit_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_audit_value_tenant_id_audit_id" ON "public"."spo_audit_value" USING "btree" ("tenant_id", "audit_id");


--
-- Name: ix_spo_file_TenantId_CompanyId_spo_content_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_file_TenantId_CompanyId_spo_content_id" ON "public"."spo_file" USING "btree" ("TenantId", "CompanyId", "spo_content_id");


--
-- Name: ix_spo_file_TenantId_CompanyId_spo_type; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_file_TenantId_CompanyId_spo_type" ON "public"."spo_file" USING "btree" ("TenantId", "CompanyId", "spo_type");


--
-- Name: ix_spo_image_TenantId_CompanyId_spo_content_id; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_image_TenantId_CompanyId_spo_content_id" ON "public"."spo_image" USING "btree" ("TenantId", "CompanyId", "spo_content_id");


--
-- Name: ix_spo_image_TenantId_CompanyId_spo_type; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_image_TenantId_CompanyId_spo_type" ON "public"."spo_image" USING "btree" ("TenantId", "CompanyId", "spo_type");


--
-- Name: ix_spo_role_implies_TenantId_ImpliedRole; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX "ix_spo_role_implies_TenantId_ImpliedRole" ON "public"."spo_role_implies" USING "btree" ("TenantId", "ImpliedRole");


--
-- Name: ux_UpgradeRecord_TenantId_CompanyId_Number; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_UpgradeRecord_TenantId_CompanyId_Number" ON "public"."UpgradeRecord" USING "btree" ("TenantId", "CompanyId", "Number") WHERE ("Number" <> 0);


--
-- Name: ux_spo_audit_seal_tenant_id_seal_number; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_audit_seal_tenant_id_seal_number" ON "public"."spo_audit_seal" USING "btree" ("tenant_id", "seal_number");


--
-- Name: ux_spo_file_TenantId_CompanyId_OwnerType_OwnerId_OwnerField; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_file_TenantId_CompanyId_OwnerType_OwnerId_OwnerField" ON "public"."spo_file" USING "btree" ("TenantId", "CompanyId", "OwnerType", "OwnerId", "OwnerField") WHERE ("IsDeleted" = false);


--
-- Name: ux_spo_file_content_TenantId_CompanyId_FileId_Seq; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_file_content_TenantId_CompanyId_FileId_Seq" ON "public"."spo_file_content" USING "btree" ("TenantId", "CompanyId", "FileId", "Seq");


--
-- Name: ux_spo_image_TenantId_CompanyId_OwnerType_OwnerId_OwnerField; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_image_TenantId_CompanyId_OwnerType_OwnerId_OwnerField" ON "public"."spo_image" USING "btree" ("TenantId", "CompanyId", "OwnerType", "OwnerId", "OwnerField") WHERE ("IsDeleted" = false);


--
-- Name: ux_spo_image_content_TenantId_CompanyId_FileId_Seq; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_image_content_TenantId_CompanyId_FileId_Seq" ON "public"."spo_image_content" USING "btree" ("TenantId", "CompanyId", "FileId", "Seq");


--
-- Name: ux_spo_keys_tenant_id_owner_kind; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_keys_tenant_id_owner_kind" ON "public"."spo_keys" USING "btree" ("tenant_id", "owner", "kind") WHERE ("state" = 1);


--
-- Name: ux_spo_member_grant_TenantId_Role_EntityId_FieldNumber; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_member_grant_TenantId_Role_EntityId_FieldNumber" ON "public"."spo_member_grant" USING "btree" ("TenantId", "Role", "EntityId", "FieldNumber");


--
-- Name: ux_spo_operation_grant_TenantId_Role_Operation; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_operation_grant_TenantId_Role_Operation" ON "public"."spo_operation_grant" USING "btree" ("TenantId", "Role", "Operation");


--
-- Name: ux_spo_protected_field_TenantId_EntityId_FieldNumber; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_protected_field_TenantId_EntityId_FieldNumber" ON "public"."spo_protected_field" USING "btree" ("TenantId", "EntityId", "FieldNumber");


--
-- Name: ux_spo_retention_policy_key; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_retention_policy_key" ON "public"."spo_retention_policy" USING "btree" ("tenant_id", "company_id", "purpose", "valid_from");


--
-- Name: ux_spo_role_TenantId_Name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_role_TenantId_Name" ON "public"."spo_role" USING "btree" ("TenantId", "Name");


--
-- Name: ux_spo_role_implies_TenantId_Role_ImpliedRole; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_role_implies_TenantId_Role_ImpliedRole" ON "public"."spo_role_implies" USING "btree" ("TenantId", "Role", "ImpliedRole");


--
-- Name: ux_spo_security_settings_TenantId_Tenant; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_security_settings_TenantId_Tenant" ON "public"."spo_security_settings" USING "btree" ("TenantId", "Tenant");


--
-- Name: ux_spo_security_version_TenantId_Tenant; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX "ux_spo_security_version_TenantId_Tenant" ON "public"."spo_security_version" USING "btree" ("TenantId", "Tenant");


--
-- Name: spo_audit trg_spo_audit_guard; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER "trg_spo_audit_guard" BEFORE DELETE OR UPDATE ON "public"."spo_audit" FOR EACH ROW EXECUTE FUNCTION "public"."spo_audit_seq_guard_fn"();


--
-- Name: spo_audit_seal trg_spo_audit_seal_guard; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER "trg_spo_audit_seal_guard" BEFORE DELETE OR UPDATE ON "public"."spo_audit_seal" FOR EACH ROW EXECUTE FUNCTION "public"."spo_audit_guard_fn"();


--
-- Name: spo_audit_value trg_spo_audit_value_guard; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER "trg_spo_audit_value_guard" BEFORE DELETE OR UPDATE ON "public"."spo_audit_value" FOR EACH ROW EXECUTE FUNCTION "public"."spo_audit_guard_fn"();


--
-- Name: UpgradeRecordLabels fk_UpgradeRecordLabels_TenantId_CompanyId_UpgradeLabel; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecordLabels"
    ADD CONSTRAINT "fk_UpgradeRecordLabels_TenantId_CompanyId_UpgradeLabel" FOREIGN KEY ("TenantId", "CompanyId", "UpgradeLabel") REFERENCES "public"."UpgradeLabel"("TenantId", "CompanyId", "Id");


--
-- Name: UpgradeRecordLabels fk_UpgradeRecordLabels_TenantId_CompanyId_UpgradeRecord; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecordLabels"
    ADD CONSTRAINT "fk_UpgradeRecordLabels_TenantId_CompanyId_UpgradeRecord" FOREIGN KEY ("TenantId", "CompanyId", "UpgradeRecord") REFERENCES "public"."UpgradeRecord"("TenantId", "CompanyId", "Id");


--
-- Name: UpgradeRecord fk_UpgradeRecord_TenantId_CompanyId_Document; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."UpgradeRecord"
    ADD CONSTRAINT "fk_UpgradeRecord_TenantId_CompanyId_Document" FOREIGN KEY ("TenantId", "CompanyId", "Document") REFERENCES "public"."spo_file"("TenantId", "CompanyId", "Id");


--
-- Name: spo_access_rule fk_spo_access_rule_TenantId_Role; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_access_rule"
    ADD CONSTRAINT "fk_spo_access_rule_TenantId_Role" FOREIGN KEY ("TenantId", "Role") REFERENCES "public"."spo_role"("TenantId", "Id");


--
-- Name: spo_member_grant fk_spo_member_grant_TenantId_Role; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_member_grant"
    ADD CONSTRAINT "fk_spo_member_grant_TenantId_Role" FOREIGN KEY ("TenantId", "Role") REFERENCES "public"."spo_role"("TenantId", "Id");


--
-- Name: spo_operation_grant fk_spo_operation_grant_TenantId_Role; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_operation_grant"
    ADD CONSTRAINT "fk_spo_operation_grant_TenantId_Role" FOREIGN KEY ("TenantId", "Role") REFERENCES "public"."spo_role"("TenantId", "Id");


--
-- Name: spo_role_implies fk_spo_role_implies_TenantId_ImpliedRole; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_role_implies"
    ADD CONSTRAINT "fk_spo_role_implies_TenantId_ImpliedRole" FOREIGN KEY ("TenantId", "ImpliedRole") REFERENCES "public"."spo_role"("TenantId", "Id");


--
-- Name: spo_role_implies fk_spo_role_implies_TenantId_Role; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY "public"."spo_role_implies"
    ADD CONSTRAINT "fk_spo_role_implies_TenantId_Role" FOREIGN KEY ("TenantId", "Role") REFERENCES "public"."spo_role"("TenantId", "Id");


--
-- PostgreSQL database dump complete
--



