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
        AND NEW.id IS NOT DISTINCT FROM OLD.id
        AND NEW.occurred_at IS NOT DISTINCT FROM OLD.occurred_at
        AND NEW.actor IS NOT DISTINCT FROM OLD.actor
        AND NEW.kind IS NOT DISTINCT FROM OLD.kind
        AND NEW.entry_hash IS NOT DISTINCT FROM OLD.entry_hash
        AND NEW.transaction_id IS NOT DISTINCT FROM OLD.transaction_id THEN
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

INSERT INTO "public"."UpgradeLabel" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2026-12-27 13:35:33.426141+01', '2026-12-27 13:35:33.426141+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, 'historic label');


--
-- Data for Name: UpgradeRecord; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024985', '2026-12-27 13:35:33.426141+01', '2026-12-27 13:35:33.426141+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, 'historic record', '\x0101a2b77fc43273d8b1236c7c825189b3684351a0916b28444363dcaf57f9f6c8dc013644365fe82d734f1155b5c72e8890977477db592f98a5384abf047dfd4750641af289400b3a8d56825990c5ddfd1a2541b8389447a57fed9d22818a8eb14e1967ab832a6741d06ec3a6', 1, '01a2b77f-c3af-74d0-baf7-83ea81133fcd');
INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024986', '2026-12-27 13:35:33.426141+01', '2026-12-27 13:35:33.631082+01', true, '2026-12-27 13:35:33.631082+01', 2, 'fixture writer', 'fixture writer', 'fixture writer', 'historic deleted record', '\x0101a2b77fc43273d8b1236c7c825189b319d324b4c225c9816290831a219a492e5f86f5cce27a3d666ef9410a39e2dad3cb37c2336cc1f2163306c98e9150d93ba1f64a5aac4cb199cd4ed90642b5d835146a39f3c3670a9b21149dbe', 2, NULL);


--
-- Data for Name: UpgradeRecordLabels; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecordLabels" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2e9caf87-c10b-41fd-a265-d84942024985');


--
-- Data for Name: spo_access_rule; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c25a-75f9-b8a4-c7bd00abf357', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, '01a2b77f-c221-7539-b2a8-101c1e655226', '2e9caf87-c10b-41fd-a265-d84942024981', 1, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c263-71d4-aa96-cfff9584d5f0', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', '2e9caf87-c10b-41fd-a265-d84942024981', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c263-75c9-8c24-d55784254424', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', '2e9caf87-c10b-41fd-a265-d84942024982', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c263-764a-9793-f4c476233712', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 127, NULL);


--
-- Data for Name: spo_audit; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c1bb-7430-a967-8dc88ddba618', NULL, 1, '2026-12-27 13:35:32.923778+01', NULL, 'system:security seed', NULL, NULL, 1, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2b77f-c008-7240-8b51-ea39cd1b8334', 1, NULL, NULL, '\x81eba2ddb34078334f97a0a68fd1732e7b81283be26d58acd8191319bb56cce7', '01a2b77f-c1bb-742f-9c76-951f422d21d8', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-75a2-a8c0-85801a30082c', NULL, 2, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2b77f-c221-7539-b2a8-101c1e655226', 1, NULL, NULL, '\xe0a54e21075a59c40620c7755132872615e609e9cc3f842e155a4809178ef4cc', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-75ef-b685-1606283dea87', NULL, 3, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2b77f-c226-72f8-8b89-b523f7dac646', 1, NULL, NULL, '\x207a79cf7f96f582c3b8de0eb65e9fd5b317ae314dd9e422a96aceb7c8ef40c4', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777d-a6f9-a29d9b1a5913', NULL, 4, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-c25a-75f9-b8a4-c7bd00abf357', 1, NULL, NULL, '\xe72c9a7daf914a1e0ea36eeea92a3f750e0fc66b41a4d1111c76140b286096e3', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-7781-8cc6-205474a1cd0f', NULL, 5, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-c263-71d4-aa96-cfff9584d5f0', 1, NULL, NULL, '\x82e282df5255c5fa457e5ba69b20137b0d9f5ebea9d2078e803150218a5aa246', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77d6-b8fd-040277c37233', NULL, 6, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-c263-75c9-8c24-d55784254424', 1, NULL, NULL, '\xcee500f7c28cf98b2fc2a336a142951675280ac6f09ebb2fb381684d0f172576', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77da-98d5-aa7450c709fd', NULL, 7, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2b77f-c263-764a-9793-f4c476233712', 1, NULL, NULL, '\xb39283d27e13892e095334a16ca891e6876e2fa2df695f25d3f45d0451ff9858', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77de-a493-c69aa2ca0fdb', NULL, 8, '2026-12-27 13:35:33.263652+01', NULL, 'system:security seed', NULL, NULL, 2, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2b77f-c008-7240-8b51-ea39cd1b8334', 2, NULL, NULL, '\xa4b2894cd1e6ad42303cb4e59147984c96e7444d9e594d0fd600dbf33a712ff7', '01a2b77f-c30f-70cc-86b6-03c26199dfce', '01a2b77f-c30e-70a1-9d28-b17386b2168a', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c32c-74c3-b660-d4a8f6562b31', NULL, 9, '2026-12-27 13:35:33.292193+01', NULL, 'system:security seed', NULL, NULL, 41, NULL, NULL, NULL, NULL, NULL, NULL, '\xb874023e48ad1440aa71ba17ea26f3e6e7d007da247038fe0130321b48b7ed41', '01a2b77f-c32c-74c4-be9e-6a5efe373acf', NULL, NULL, 'SecuritySeed', NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-721c-a48a-8b820cf8deff', '2e9caf87-c10b-41fd-a265-d84942024984', 10, '2026-12-27 13:35:33.60694+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 1, NULL, NULL, '\xf29a081d8d4f198528d63ab5dc3b2a1e477abd9be88d32ff4628a1976529b577', '01a2b77f-c466-721b-b8e3-a5b0fe1cb1b5', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-76bc-a251-869e1b88dbc8', '2e9caf87-c10b-41fd-a265-d84942024984', 11, '2026-12-27 13:35:33.60694+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024982', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeLabel', '2e9caf87-c10b-41fd-a265-d84942024987', 1, NULL, NULL, '\xf6354fc1714f4c950ed67528d061b8dfe4cb54687eced5f47fd572f3188a1505', '01a2b77f-c466-721b-b8e3-a5b0fe1cb1b5', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77d7-899d-b0244b48c24d', '2e9caf87-c10b-41fd-a265-d84942024984', 12, '2026-12-27 13:35:33.60694+01', NULL, 'fixture writer', NULL, NULL, 1, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'Frelis.SPO.Abstractions.Files.SpoFile', '01a2b77f-c3af-74d0-baf7-83ea81133fcd', 1, NULL, NULL, '\xc4cd49c482093c37cb9f9e973e022fc6e3fd0e762f16f3e761bc35e3f5afacdc', '01a2b77f-c466-721b-b8e3-a5b0fe1cb1b5', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e1-87b2-be3ea21a37fe', '2e9caf87-c10b-41fd-a265-d84942024984', 13, '2026-12-27 13:35:33.60694+01', NULL, 'fixture writer', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024985', 1, NULL, NULL, '\x2573c1c1fc7a340b74cb397b4a833ee9901745a394aab4b438875563b5b24cb0', '01a2b77f-c466-721b-b8e3-a5b0fe1cb1b5', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e6-955a-3c854f141778', '2e9caf87-c10b-41fd-a265-d84942024984', 14, '2026-12-27 13:35:33.60694+01', NULL, 'fixture writer', NULL, NULL, 7, '2e9caf87-c10b-41fd-a265-d84942024982', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeLabel', '2e9caf87-c10b-41fd-a265-d84942024987', NULL, '2e9caf87-c10b-41fd-a265-d84942024981', '2e9caf87-c10b-41fd-a265-d84942024985', '\xce6db5ff36f760769b7e8b06aec6ff267dd115474b68c9626362d0e1221770cf', '01a2b77f-c466-721b-b8e3-a5b0fe1cb1b5', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c49c-766b-a64e-a13aaf9e1f1b', '2e9caf87-c10b-41fd-a265-d84942024984', 15, '2026-12-27 13:35:33.660485+01', NULL, 'fixture writer', NULL, NULL, 3, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 2, NULL, NULL, '\x7c9c74f5f5404420c429dcd7ade948c3e7b7f11018dc754c5e391a7de35b26ed', '01a2b77f-c49c-7647-9610-cf878b6f4f29', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c4dd-7010-bc96-8804fa9512a7', NULL, NULL, '2026-12-27 13:35:33.72538+01', NULL, 'system:seal upgrade fixture', NULL, NULL, 18, NULL, NULL, NULL, NULL, NULL, NULL, '\xe1d79b07893ff9033d376dba89192bb13c3964ad8eafe2bdb4d6a498b3550013', '01a2b77f-c4dd-7431-b7f1-270f2471661a', NULL, NULL, 'OK seals=1 entries=15', NULL);


--
-- Data for Name: spo_audit_seal; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_seal" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c4c1-7679-ad42-2f114adc5fa6', 1, 1, 15, '2026-12-27 13:35:33.680344+01', '\x8570a638f99e16dd26d0b6b60f3190a4179082c08e6aa62cdeea321cb1fc23e3', NULL, '\x63cabeebb02e0122d2953470f1bb659945ac71a6c941ad20f847bdd69b278a2e', '01a2b77f-c4c1-7678-8b8a-1318b096e4d7', 1);


--
-- Data for Name: spo_audit_value; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c1bb-74d2-8654-516165ff1a5e', '01a2b77f-c1bb-7430-a967-8dc88ddba618', 1, 'Tenant', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c1bb-7592-8236-59766e146ac7', '01a2b77f-c1bb-7430-a967-8dc88ddba618', 2, 'Counter', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-75a3-b2bd-8836af8b0298', '01a2b77f-c30f-75a2-a8c0-85801a30082c', 1, 'Name', 0, NULL, 'Fixture.Reader', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-75a4-82df-2a1a83ed06d8', '01a2b77f-c30f-75a2-a8c0-85801a30082c', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-75a5-8fe4-74ec79dbbb77', '01a2b77f-c30f-75a2-a8c0-85801a30082c', 4, 'CodeHash', 0, NULL, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777a-a001-ed23960290a3', '01a2b77f-c30f-75ef-b685-1606283dea87', 1, 'Name', 0, NULL, 'Fixture.Writer', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777b-babb-7ebff83173ee', '01a2b77f-c30f-75ef-b685-1606283dea87', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777c-b330-8a8852cdb0e4', '01a2b77f-c30f-75ef-b685-1606283dea87', 4, 'CodeHash', 0, NULL, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777e-9b68-c8088008dcf7', '01a2b77f-c30f-777d-a6f9-a29d9b1a5913', 1, 'Role', 0, NULL, '01a2b77f-c221-7539-b2a8-101c1e655226', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-777f-813b-658a65ff1b78', '01a2b77f-c30f-777d-a6f9-a29d9b1a5913', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-7780-b371-7fdce14ea74a', '01a2b77f-c30f-777d-a6f9-a29d9b1a5913', 3, 'Operations', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-7782-8c32-c7c52cdb68e3', '01a2b77f-c30f-7781-8cc6-205474a1cd0f', 1, 'Role', 0, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-7783-99e2-81b725d501d5', '01a2b77f-c30f-7781-8cc6-205474a1cd0f', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77d5-a942-30869789b384', '01a2b77f-c30f-7781-8cc6-205474a1cd0f', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77d7-a836-17be889b0167', '01a2b77f-c30f-77d6-b8fd-040277c37233', 1, 'Role', 0, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77d8-af04-f74b7d445ef9', '01a2b77f-c30f-77d6-b8fd-040277c37233', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024982', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77d9-9482-a927f7e775dc', '01a2b77f-c30f-77d6-b8fd-040277c37233', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77db-9115-b41b7ebe2651', '01a2b77f-c30f-77da-98d5-aa7450c709fd', 1, 'Role', 0, NULL, '01a2b77f-c226-72f8-8b89-b523f7dac646', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77dc-a51d-7e0eb9f312a2', '01a2b77f-c30f-77da-98d5-aa7450c709fd', 2, 'EntityId', 0, NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77dd-8263-745fd0f7d7c1', '01a2b77f-c30f-77da-98d5-aa7450c709fd', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c30f-77df-9b94-7bd6865ad942', '01a2b77f-c30f-77de-a493-c69aa2ca0fdb', 2, 'Counter', 0, '1', '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-72be-b480-b180d0f8c273', '01a2b77f-c466-721c-a48a-8b820cf8deff', 1, 'Name', 0, NULL, 'historic deleted record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-76bb-98b5-3223b623069b', '01a2b77f-c466-721c-a48a-8b820cf8deff', 3, 'Number', 0, NULL, '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-76bd-8e70-780cdd5a998a', '01a2b77f-c466-76bc-a251-869e1b88dbc8', 1, 'Name', 0, NULL, 'historic label', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77d8-9680-7c9f771f538e', '01a2b77f-c466-77d7-899d-b0244b48c24d', 1, 'FileName', 0, NULL, 'document.txt', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77d9-90bb-701bdeb151c9', '01a2b77f-c466-77d7-899d-b0244b48c24d', 2, 'MimeType', 0, NULL, 'text/plain', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77da-be61-e12699544481', '01a2b77f-c466-77d7-899d-b0244b48c24d', 3, 'Size', 0, NULL, '18', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77db-990d-2aa2b3565dfe', '01a2b77f-c466-77d7-899d-b0244b48c24d', 4, 'Sha256', 4, NULL, '32:fa53fe7fe1e3cfd97d95e2fa3e0ec95fd5e957792ffd84c0095703b010828f4f', NULL, NULL, '01a2b77f-c432-73d8-b123-6c7c825189b3');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77dc-a2b7-90eb49973a44', '01a2b77f-c466-77d7-899d-b0244b48c24d', 5, 'Store', 0, NULL, 'Database', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77dd-abd6-d58e060ebbe0', '01a2b77f-c466-77d7-899d-b0244b48c24d', 6, 'OwnerType', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77de-a6a9-aaf11fe3fb54', '01a2b77f-c466-77d7-899d-b0244b48c24d', 7, 'OwnerId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024985', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77df-881f-a7f2603302b4', '01a2b77f-c466-77d7-899d-b0244b48c24d', 8, 'OwnerField', 0, NULL, '4', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e0-b45d-591d3abf5343', '01a2b77f-c466-77d7-899d-b0244b48c24d', 14, 'DetectedType', 6, NULL, NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e2-b784-dd2771c41c48', '01a2b77f-c466-77e1-87b2-be3ea21a37fe', 1, 'Name', 0, NULL, 'historic record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e3-91f0-109ef8f92bfc', '01a2b77f-c466-77e1-87b2-be3ea21a37fe', 2, 'Reference', 2, NULL, 'AQGit3/EMnPYsSNsfIJRibORQPotY+AWj+K3TB/WUvSgNNtCeOO/TlMu1idw2w+CAD4Wb+vwwutoCBmI+pJv9B2nDsAO0C6PgKCch7wr1DX+azYz6iwG8rYp0mp9sQ==', NULL, NULL, '01a2b77f-c432-73d8-b123-6c7c825189b3');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e4-8516-eb26016147b3', '01a2b77f-c466-77e1-87b2-be3ea21a37fe', 3, 'Number', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c466-77e5-811b-c97aad5c6323', '01a2b77f-c466-77e1-87b2-be3ea21a37fe', 4, 'Document', 0, NULL, '01a2b77f-c3af-74d0-baf7-83ea81133fcd', NULL, NULL, NULL);


--
-- Data for Name: spo_file; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-c3af-74d0-baf7-83ea81133fcd', '2026-12-27 13:35:33.426141+01', '2026-12-27 13:35:33.426141+01', false, NULL, 1, 'fixture writer', 'fixture writer', NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'document.txt', 'text/plain', 18, '\x56629a18b9723ef8c6865a1c891d96527aa6be3f90e28feb25255737c46a3bc6', 'Database', '2e9caf87-c10b-41fd-a265-d84942024981', '2e9caf87-c10b-41fd-a265-d84942024985', 4, NULL, NULL, 'text/plain');


--
-- Data for Name: spo_file_content; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file_content" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-c45e-7105-ada8-2b3d8ad912b9', '01a2b77f-c3af-74d0-baf7-83ea81133fcd', 0, '\x686973746f72696320646f63756d656e740a');


--
-- Data for Name: spo_image; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_image_content; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_keys; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c42c-73c8-85b9-f976b25b67bb', 1, '2e9caf87-c10b-41fd-a265-d84942024984', '00000000-0000-0000-0000-000000000000', '\x014a23ee1b6b1d0d1855d77582de570e2a4c7306baabb8e0b655cf498f2b282d54b433adebbf6439ad340dc537d49e486f0e07724bce43d646b08d2dc7', 1, '2026-12-27 13:35:33.548817+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c432-73d8-b123-6c7c825189b3', 2, '2e9caf87-c10b-41fd-a265-d84942024984', '01a2b77f-c42c-73c8-85b9-f976b25b67bb', '\x01046a1f4b83146b230eebe833724832cec4cecce3b32c5b51b842ec56672d802399a92b89033d2d116d77c5f0abafeb69fd09d553ae8ae8b550e2cfe1', 1, '2026-12-27 13:35:33.554065+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c4c1-7678-8b8a-1318b096e4d7', 2, '', '00000000-0000-0000-0000-000000000000', '\x01e3096fe2ba20f36e0d6c588430cc0e2f5f33ce40a204a94a4c79629873445dc3ae093af9faa26b23be2165e1a77f098114fffc3436e3a3a6ad39b452', 1, '2026-12-27 13:35:33.697589+01', NULL, NULL);


--
-- Data for Name: spo_member_grant; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_migrations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-personal-data', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-audit', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-tenant-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-types', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('app', 0, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-27T12:35:31.953292Z', '0.1.0.0', 0);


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

INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c221-7539-b2a8-101c1e655226', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, 'Fixture.Reader', false, true, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0');
INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c226-72f8-8b89-b523f7dac646', '2026-12-27 13:35:33.113749+01', '2026-12-27 13:35:33.113749+01', 1, NULL, NULL, 'Fixture.Writer', false, true, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2');


--
-- Data for Name: spo_role_implies; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_settings; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_version; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_security_version" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2b77f-c008-7240-8b51-ea39cd1b8334', '2026-12-27 13:35:32.822867+01', '2026-12-27 13:35:33.113749+01', 2, NULL, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', 2);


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



