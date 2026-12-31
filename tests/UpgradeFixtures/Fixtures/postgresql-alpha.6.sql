--
-- PostgreSQL database dump
--



SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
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

INSERT INTO "public"."UpgradeLabel" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2026-12-29 13:27:49.715412+01', '2026-12-29 13:27:49.715412+01', false, NULL, 1, NULL, NULL, NULL, 'historic label');


--
-- Data for Name: UpgradeRecord; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024985', '2026-12-29 13:27:49.715412+01', '2026-12-29 13:27:49.715412+01', false, NULL, 1, NULL, NULL, NULL, 'historic record', '\x0101a2c1c568a07114b2ee463c987de790cbee5307d8153eee7e5bf9935c47bf938d609ca40cd863a1587aacf056540287604c6f7341fd41927975f4e9801172f98840132295e90cb77dc19c5da140c8d55cf22ca0e7de46e3fb92d3c625ebcf176fe9d3546ea3cb9cb64e595c', 1, '01a2c1c5-6850-74c9-b097-4450cdf863fa');
INSERT INTO "public"."UpgradeRecord" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024986', '2026-12-29 13:27:49.715412+01', '2026-12-29 13:27:49.856269+01', true, '2026-12-29 13:27:49.856269+01', 2, NULL, NULL, NULL, 'historic deleted record', '\x0101a2c1c568a07114b2ee463c987de790b15cc2d92b5bd2319e01d2d4261101069a564a929a1f71812b53fdf62abffde1361f61e88f8d1c827f3ce9864b236ddc29b4a8dedfe0c84992e1f2908a6280e5ae4faf35c796deb2f2332650', 2, NULL);


--
-- Data for Name: UpgradeRecordLabels; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."UpgradeRecordLabels" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '2e9caf87-c10b-41fd-a265-d84942024987', '2e9caf87-c10b-41fd-a265-d84942024985');


--
-- Data for Name: spo_access_rule; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-6753-70d4-b21a-2b1147d11874', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, '01a2c1c5-6720-73b9-a988-2e3c70f45684', '2e9caf87-c10b-41fd-a265-d84942024981', 1, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-675c-709a-b6d2-f71137b29378', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', '2e9caf87-c10b-41fd-a265-d84942024981', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-675c-77c3-a5b3-89433f429d05', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', '2e9caf87-c10b-41fd-a265-d84942024982', 127, NULL);
INSERT INTO "public"."spo_access_rule" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-675c-77c4-ad3f-d32c484acd19', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 127, NULL);


--
-- Data for Name: spo_audit; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-66ba-7341-958c-4d7c99e6e294', NULL, 1, '2026-12-29 13:27:49.306867+01', NULL, 'system:security seed', NULL, NULL, 1, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2c1c5-64f9-74fe-a6a3-7610d26db61d', 1, NULL, NULL, '\x47ca0dcbc54c80f1fde5eecc99e9611dfab1878267287ee3174dfe730bd0fc9f', '01a2c1c5-66ba-7340-a51a-ed4e97b09b51', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77f5-8a8b-c5d3748f93ed', NULL, 2, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2c1c5-6720-73b9-a988-2e3c70f45684', 1, NULL, NULL, '\x973ab842e2608cae36d23c7c3f7d412a00839f1fd62a454c5ea2ae3ab43fafba', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77f9-9a31-342cc6e67a47', NULL, 3, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '60aa6eec-0a8f-47a7-ba7f-c9d1f2908ab0', 'Frelis.SPO.Security.SpoRole', '01a2c1c5-6725-74e0-9441-880a99b4ab95', 1, NULL, NULL, '\xc7ceb80b9af21f95f3ba5bd5654e4daaf5a5cdb6137dbe7203f1ce99a562f225', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77fd-bd34-485354052b9e', NULL, 4, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2c1c5-6753-70d4-b21a-2b1147d11874', 1, NULL, NULL, '\x2ac4f94b6e0a70652b00612525f21b62e08b11ac7fafd32e725367647633c35b', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7801-84c0-e8aad8c60c25', NULL, 5, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2c1c5-675c-709a-b6d2-f71137b29378', 1, NULL, NULL, '\x6410737444d0e42fd2d0c0b6b1f5cedb556170820cd2b9ef18f6902002d7c9de', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7805-b794-da26781953a1', NULL, 6, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2c1c5-675c-77c3-a5b3-89433f429d05', 1, NULL, NULL, '\x122373f8615596fa2c5b148296879b9d65be5e203572e610e2f9b7a0d12883df', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7809-a4fc-916a6985b445', NULL, 7, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 1, '1e449008-33f7-430a-add5-de49487f349d', 'Frelis.SPO.Security.SpoAccessRule', '01a2c1c5-675c-77c4-ad3f-d32c484acd19', 1, NULL, NULL, '\x90c0ba2b6860088380e1af8f5a9b2a3d75471e11e69b2185d2e0e48f2da271e6', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-780d-8238-5eee6dcb40de', NULL, 8, '2026-12-29 13:27:49.644447+01', NULL, 'system:security seed', NULL, NULL, 2, 'c92796e5-0dec-4fb8-8de2-ea789a0e6d48', 'Frelis.SPO.Security.SpoSecurityVersion', '01a2c1c5-64f9-74fe-a6a3-7610d26db61d', 2, NULL, NULL, '\x2831f7245ea2f0810e5d4fa4654b367f0e8d554d387f82cfddb07ae8aa753346', '01a2c1c5-680c-77f4-adf2-50ce93311473', '01a2c1c5-680b-7121-bf90-04b06ac93334', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-6829-7458-b992-3efe43aaded3', NULL, 9, '2026-12-29 13:27:49.673569+01', NULL, 'system:security seed', NULL, NULL, 41, NULL, NULL, NULL, NULL, NULL, NULL, '\x7ea7ff1f8fabbf5cce50a7aa2052e503caf8ce2523688a4de1a1aaf8d2336b75', '01a2c1c5-6829-757e-a897-64615c7bf53a', NULL, NULL, 'SecuritySeed', NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-75ca-9860-1d34f4e21c52', NULL, 10, '2026-12-29 13:27:49.834714+01', NULL, 'system:seed upgrade fixture', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 1, NULL, NULL, '\x7b39a7da454cba04d1e578d6257c4ba5f736767046bb8b89dbc55019a6422c32', '01a2c1c5-68ca-75c9-ad85-92815ba29843', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-7625-9bd5-1b624cbe4664', '2e9caf87-c10b-41fd-a265-d84942024984', 11, '2026-12-29 13:27:49.834714+01', NULL, 'system:seed upgrade fixture', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024982', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeLabel', '2e9caf87-c10b-41fd-a265-d84942024987', 1, NULL, NULL, '\xea90a833daea697ae668e8a99dc7d0958fae071e3eec477475d2b73597153360', '01a2c1c5-68ca-75c9-ad85-92815ba29843', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', NULL, 12, '2026-12-29 13:27:49.834714+01', NULL, 'system:seed upgrade fixture', NULL, NULL, 1, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'Frelis.SPO.Abstractions.Files.SpoFile', '01a2c1c5-6850-74c9-b097-4450cdf863fa', 1, NULL, NULL, '\x35edd226f87f50d90c39bd5183918ba9ccf239e8278094aa856184c87e86057e', '01a2c1c5-68ca-75c9-ad85-92815ba29843', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c5-91a7-e8551f940444', NULL, 13, '2026-12-29 13:27:49.834714+01', NULL, 'system:seed upgrade fixture', NULL, NULL, 1, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024985', 1, NULL, NULL, '\xb042ed75325bc5689b837ee985234f88e8d95cb5e3729f9beec5024b3247e151', '01a2c1c5-68ca-75c9-ad85-92815ba29843', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68f1-717d-bdf7-3cb36b6a156a', NULL, 14, '2026-12-29 13:27:49.873506+01', NULL, 'system:seed upgrade fixture', NULL, NULL, 3, '2e9caf87-c10b-41fd-a265-d84942024981', 'Frelis.SPO.Tests.UpgradeFixtures.UpgradeRecord', '2e9caf87-c10b-41fd-a265-d84942024986', 2, NULL, NULL, '\xc0899f5a09b5b4e5e78857dd0452fca3031b21458f50c0dba65c9213c1afc167', '01a2c1c5-68f1-7125-a701-d3293c7adb49', NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-69ed-76b8-ae02-a81032b8e476', NULL, NULL, '2026-12-29 13:27:50.125531+01', NULL, 'system:seal upgrade fixture', NULL, NULL, 18, NULL, NULL, NULL, NULL, NULL, NULL, '\xc03c3edaacb2eafca83cb0eb43e0efca249524740f45dbf504566aaef1e53d85', '01a2c1c5-69ed-7740-9b80-445aacd8cc42', NULL, NULL, 'OK seals=1 entries=14', NULL);


--
-- Data for Name: spo_audit_seal; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_seal" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-69c7-7297-bc26-3f1bf5804fa0', 1, 1, 14, '2026-12-29 13:27:50.087034+01', '\x0ff5eea07ae0b76c0cf38a8c96122543c1c0c4d6ed9710d77c9c36a3aaa8d5df', NULL, '\x5c4eeedd30e85055af1b29b9aefff77e7b96f2e9c6b7ce34cedb3d7d536edd57', '01a2c1c5-68c4-7106-b6c8-61eefb5631fa', 1);


--
-- Data for Name: spo_audit_value; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-66ba-74b7-9b4b-406f5684316c', '01a2c1c5-66ba-7341-958c-4d7c99e6e294', 1, 'Tenant', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-66ba-759a-b4df-8d672abe2c42', '01a2c1c5-66ba-7341-958c-4d7c99e6e294', 2, 'Counter', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77f6-b453-69b7545b10e9', '01a2c1c5-680c-77f5-8a8b-c5d3748f93ed', 1, 'Name', 0, NULL, 'Fixture.Reader', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77f7-983a-ca08fa7b2e5c', '01a2c1c5-680c-77f5-8a8b-c5d3748f93ed', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77f8-8501-99ea53f2718c', '01a2c1c5-680c-77f5-8a8b-c5d3748f93ed', 4, 'CodeHash', 0, NULL, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77fa-bf88-b3861c6b96a5', '01a2c1c5-680c-77f9-9a31-342cc6e67a47', 1, 'Name', 0, NULL, 'Fixture.Writer', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77fb-ba76-d28b58ab120e', '01a2c1c5-680c-77f9-9a31-342cc6e67a47', 3, 'IsCodeDefined', 0, NULL, 'true', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77fc-a6cb-4c0896cc0f83', '01a2c1c5-680c-77f9-9a31-342cc6e67a47', 4, 'CodeHash', 0, NULL, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77fe-8495-4f21c4ca3ec3', '01a2c1c5-680c-77fd-bd34-485354052b9e', 1, 'Role', 0, NULL, '01a2c1c5-6720-73b9-a988-2e3c70f45684', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-77ff-95de-2e3f11eade2f', '01a2c1c5-680c-77fd-bd34-485354052b9e', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7800-9da3-4ce29088c770', '01a2c1c5-680c-77fd-bd34-485354052b9e', 3, 'Operations', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7802-878c-a822dfa32946', '01a2c1c5-680c-7801-84c0-e8aad8c60c25', 1, 'Role', 0, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7803-95b1-7655619b4e63', '01a2c1c5-680c-7801-84c0-e8aad8c60c25', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7804-892e-92429e9c88f6', '01a2c1c5-680c-7801-84c0-e8aad8c60c25', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7806-b3c6-7b31433256b9', '01a2c1c5-680c-7805-b794-da26781953a1', 1, 'Role', 0, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7807-8c2e-daed5525cbfc', '01a2c1c5-680c-7805-b794-da26781953a1', 2, 'EntityId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024982', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-7808-a83a-bd7bd9bcca78', '01a2c1c5-680c-7805-b794-da26781953a1', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-780a-86e1-dc49d7535631', '01a2c1c5-680c-7809-a4fc-916a6985b445', 1, 'Role', 0, NULL, '01a2c1c5-6725-74e0-9441-880a99b4ab95', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-780b-b5d7-10a64d8caf24', '01a2c1c5-680c-7809-a4fc-916a6985b445', 2, 'EntityId', 0, NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-780c-87dd-093e936bb5ee', '01a2c1c5-680c-7809-a4fc-916a6985b445', 3, 'Operations', 0, NULL, '127', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-680c-780e-be97-8d0df13c09b6', '01a2c1c5-680c-780d-8238-5eee6dcb40de', 2, 'Counter', 0, '1', '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-7623-8e91-7d1dfcf7d006', '01a2c1c5-68ca-75ca-9860-1d34f4e21c52', 1, 'Name', 0, NULL, 'historic deleted record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-7624-89be-731c28d196bc', '01a2c1c5-68ca-75ca-9860-1d34f4e21c52', 3, 'Number', 0, NULL, '2', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76b1-958c-e6677e7ccaaa', '01a2c1c5-68ca-7625-9bd5-1b624cbe4664', 1, 'Name', 0, NULL, 'historic label', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76b3-b3a8-740e95815c8b', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 1, 'FileName', 0, NULL, 'document.txt', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76ca-b960-901b8983b737', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 2, 'MimeType', 0, NULL, 'text/plain', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76cb-bf8c-60596c9106cb', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 3, 'Size', 0, NULL, '18', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76cc-a489-e48ec4f72938', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 4, 'Sha256', 4, NULL, '32:836423f7aea95177d442f45251052db04ba775eca91918b74c77127d9e68046a', NULL, NULL, '01a2c1c5-68c4-7106-b6c8-61eefb5631fa');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-76cd-bbab-e3c50297178e', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 5, 'Store', 0, NULL, 'Database', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c1-9afc-9ff99fb09a69', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 6, 'OwnerType', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024981', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c2-b6c7-21c2cb67ff06', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 7, 'OwnerId', 0, NULL, '2e9caf87-c10b-41fd-a265-d84942024985', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c3-b999-d3be14ef31b4', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 8, 'OwnerField', 0, NULL, '4', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c4-bcd4-52f6d246df45', '01a2c1c5-68ca-76b2-95b0-88af50f4f08d', 14, 'DetectedType', 6, NULL, NULL, NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c6-a42c-e251fc7ed3c3', '01a2c1c5-68ca-77c5-91a7-e8551f940444', 1, 'Name', 0, NULL, 'historic record', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c7-b5a3-70871eb6bce8', '01a2c1c5-68ca-77c5-91a7-e8551f940444', 2, 'Reference', 2, NULL, 'AQGiwcVoxHEGtshh7vtWMfoF2hLod1CFbWX19NABerDemQ/QFnYr7QnVQvKWbdyAHRlYz+fslO2wmBkl+dcHjL+7bHCVQOjqCSablXtJfWTGG0ElvdxVFlGKJBM9kg==', NULL, NULL, '01a2c1c5-68c4-7106-b6c8-61eefb5631fa');
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c8-bc00-a43cab4ff0d0', '01a2c1c5-68ca-77c5-91a7-e8551f940444', 3, 'Number', 0, NULL, '1', NULL, NULL, NULL);
INSERT INTO "public"."spo_audit_value" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68ca-77c9-8185-67a83c0daa23', '01a2c1c5-68ca-77c5-91a7-e8551f940444', 4, 'Document', 0, NULL, '01a2c1c5-6850-74c9-b097-4450cdf863fa', NULL, NULL, NULL);


--
-- Data for Name: spo_file; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2c1c5-6850-74c9-b097-4450cdf863fa', '2026-12-29 13:27:49.715412+01', '2026-12-29 13:27:49.715412+01', false, NULL, 1, NULL, NULL, NULL, '01a241b9-bab7-7bb6-8c5d-d9ea9b63511e', 'document.txt', 'text/plain', 18, '\x56629a18b9723ef8c6865a1c891d96527aa6be3f90e28feb25255737c46a3bc6', 'Database', '2e9caf87-c10b-41fd-a265-d84942024981', '2e9caf87-c10b-41fd-a265-d84942024985', 4, NULL, NULL, 'text/plain');


--
-- Data for Name: spo_file_content; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_file_content" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '2e9caf87-c10b-41fd-a265-d84942024984', '01a2c1c5-68c0-7416-aebf-fb6406b0bc4c', '01a2c1c5-6850-74c9-b097-4450cdf863fa', 0, '\x686973746f72696320646f63756d656e740a');


--
-- Data for Name: spo_image; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_image_content; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_keys; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-689a-71be-b921-01b3f28757f2', 1, '2e9caf87-c10b-41fd-a265-d84942024984', '00000000-0000-0000-0000-000000000000', '\x014da4ec6b5900d34f07d94d850be53947192e2f1365aa319e0c6d7fe8bcf8f3871c556deede998b16bd215437531dc0ddc8361fe8f24ed0c3db587d25', 1, '2026-12-29 13:27:49.786604+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68a0-7114-b2ee-463c987de790', 2, '2e9caf87-c10b-41fd-a265-d84942024984', '01a2c1c5-689a-71be-b921-01b3f28757f2', '\x0134b206e8a33a7c4b7a0f03f8b0d6ba1efef8713ccacd42b583c0ef653316cb1422f14f552d943a403b0706f75a7e6ed1404f1e5c8cf6bcfad161b382', 1, '2026-12-29 13:27:49.7922+01', NULL, NULL);
INSERT INTO "public"."spo_keys" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-68c4-7106-b6c8-61eefb5631fa', 2, '', '00000000-0000-0000-0000-000000000000', '\x01559a69fef02f9d9576ffa7a38919ed23c6d7ce234ab3ff85d524b50ca8b5df39540d05150f6c1acd177932a44a40b2633bf1f988b4dc5fcf3ebc726b', 1, '2026-12-29 13:27:49.828398+01', NULL, NULL);


--
-- Data for Name: spo_member_grant; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_migrations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-personal-data', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-audit', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-tenant-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-keys', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo-types', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('frankenspo', 1, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);
INSERT INTO "public"."spo_migrations" VALUES ('app', 0, 'install', 'install', NULL, '', '43c859bb814bb1806f587a9222d28b152af7b4837b30ac00ac473e32c6d0a4aa', false, 'applied', '2026-12-29T12:27:48.324926Z', '0.1.0.0', 0);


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

INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-6720-73b9-a988-2e3c70f45684', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, 'Fixture.Reader', false, true, '3875106654a0fa128e0e858ad2b51e8358be319357aefeeb9d6dab853dc6fbd0');
INSERT INTO "public"."spo_role" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-6725-74e0-9441-880a99b4ab95', '2026-12-29 13:27:49.489726+01', '2026-12-29 13:27:49.489726+01', 1, NULL, NULL, 'Fixture.Writer', false, true, 'c0e129ab6f3b743af94002c4b78c50164cefdf7592f29634060cc8f8163ae2f2');


--
-- Data for Name: spo_role_implies; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_settings; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: spo_security_version; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO "public"."spo_security_version" VALUES ('2e9caf87-c10b-41fd-a265-d84942024983', '01a2c1c5-64f9-74fe-a6a3-7610d26db61d', '2026-12-29 13:27:49.209699+01', '2026-12-29 13:27:49.489726+01', 2, NULL, NULL, '2e9caf87-c10b-41fd-a265-d84942024983', 2);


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
