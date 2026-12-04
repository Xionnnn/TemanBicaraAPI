-- Run with the API stopped. Export the mapping result only after COMMIT succeeds.
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL row_security = off;
LOCK TABLE public.assets, public.sessions, public.event_logs IN ACCESS EXCLUSIVE MODE;

CREATE TEMP TABLE tb_activity_uuid_map (
    entity text NOT NULL,
    legacy_id bigint NOT NULL,
    uuid_id uuid NOT NULL DEFAULT gen_random_uuid(),
    PRIMARY KEY (entity, legacy_id),
    UNIQUE (entity, uuid_id)
) ON COMMIT DROP;
CREATE TEMP TABLE tb_activity_uuid_foreign_keys (
    name text NOT NULL,
    definition text NOT NULL
) ON COMMIT DROP;
CREATE TEMP TABLE tb_activity_uuid_sequences (sequence_oid oid NOT NULL) ON COMMIT DROP;

CREATE FUNCTION pg_temp.tb_activity_uuid(entity_name text, old_id bigint)
RETURNS uuid LANGUAGE sql STABLE STRICT AS $function$
    SELECT uuid_id FROM pg_temp.tb_activity_uuid_map
    WHERE entity = entity_name AND legacy_id = old_id
$function$;

CREATE FUNCTION pg_temp.tb_asset_uuid(value jsonb)
RETURNS jsonb LANGUAGE sql STABLE AS $function$
    SELECT coalesce(
        (SELECT to_jsonb(uuid_id::text) FROM pg_temp.tb_activity_uuid_map
         WHERE entity = 'asset' AND legacy_id::text = value #>> '{}'), value)
$function$;

CREATE FUNCTION pg_temp.tb_activity_payload(event_type text, value jsonb)
RETURNS jsonb LANGUAGE plpgsql STABLE AS $function$
DECLARE items jsonb;
BEGIN
    IF jsonb_typeof(value) IS DISTINCT FROM 'object'
        OR value -> 'version' IS DISTINCT FROM '1'::jsonb THEN RETURN value; END IF;
    IF event_type = 'asset_selected' AND value ? 'assetId' THEN
        RETURN jsonb_set(value, '{assetId}', pg_temp.tb_asset_uuid(value -> 'assetId'), false);
    END IF;
    IF event_type = 'message_completed' AND jsonb_typeof(value -> 'items') = 'array' THEN
        SELECT coalesce(jsonb_agg(
            CASE WHEN jsonb_typeof(item) = 'object' AND item ? 'assetId'
                THEN jsonb_set(item, '{assetId}', pg_temp.tb_asset_uuid(item -> 'assetId'), false)
                ELSE item END ORDER BY position), '[]'::jsonb)
        INTO items FROM jsonb_array_elements(value -> 'items') WITH ORDINALITY AS entries(item, position);
        RETURN jsonb_set(value, '{items}', items, false);
    END IF;
    RETURN value;
END;
$function$;

DO $migration$
DECLARE
    uuid_columns integer;
    integer_columns integer;
    item record;
    table_name text;
BEGIN
    SELECT count(*) FILTER (WHERE a.atttypid = 'uuid'::regtype),
           count(*) FILTER (WHERE a.atttypid = 'bigint'::regtype)
    INTO uuid_columns, integer_columns
    FROM pg_attribute a
    WHERE NOT a.attisdropped AND (
        (a.attrelid IN ('public.assets'::regclass, 'public.sessions'::regclass, 'public.event_logs'::regclass) AND a.attname = 'id')
        OR (a.attrelid = 'public.event_logs'::regclass AND a.attname = 'sessionsid'));
    IF uuid_columns = 4 THEN
        RAISE NOTICE 'Session, event and asset IDs already use UUID; no conversion performed.';
        RETURN;
    END IF;
    IF integer_columns <> 4 THEN
        RAISE EXCEPTION 'Expected four bigint columns, or four UUID columns on rerun. Mixed/unsupported schemas require explicit review.';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_trigger WHERE NOT tgisinternal
            AND tgrelid IN ('public.assets'::regclass, 'public.sessions'::regclass, 'public.event_logs'::regclass)
    ) THEN
        RAISE EXCEPTION 'Custom triggers on the affected tables require review before UUID conversion.';
    END IF;
    IF EXISTS (
        SELECT 1 FROM pg_constraint c
        JOIN pg_attribute referenced ON referenced.attrelid = c.confrelid AND referenced.attname = 'id'
        WHERE c.contype = 'f' AND referenced.attnum = ANY(c.confkey)
            AND c.confrelid IN ('public.assets'::regclass, 'public.sessions'::regclass, 'public.event_logs'::regclass)
            AND NOT (c.conrelid = 'public.event_logs'::regclass AND c.confrelid = 'public.sessions'::regclass
                AND c.confkey = ARRAY[referenced.attnum]::smallint[]
                AND c.conkey = ARRAY[(SELECT attnum FROM pg_attribute
                    WHERE attrelid = 'public.event_logs'::regclass AND attname = 'sessionsid')]::smallint[])
    ) THEN
        RAISE EXCEPTION 'Additional foreign keys reference these IDs. Extend this migration before converting them.';
    END IF;
    IF EXISTS (SELECT 1 FROM public.event_logs e LEFT JOIN public.sessions s ON s.id = e.sessionsid WHERE s.id IS NULL) THEN
        RAISE EXCEPTION 'An event references a missing session; no conversion was performed.';
    END IF;

    INSERT INTO tb_activity_uuid_map (entity, legacy_id)
        SELECT 'asset', id FROM public.assets UNION ALL
        SELECT 'session', id FROM public.sessions UNION ALL
        SELECT 'event', id FROM public.event_logs;
    INSERT INTO tb_activity_uuid_foreign_keys (name, definition)
        SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint
        WHERE contype = 'f' AND conrelid = 'public.event_logs'::regclass
            AND confrelid = 'public.sessions'::regclass;
    INSERT INTO tb_activity_uuid_sequences (sequence_oid)
        SELECT value::regclass::oid FROM (
            SELECT pg_get_serial_sequence('public.' || name, 'id') AS value
            FROM unnest(ARRAY['assets', 'sessions', 'event_logs']) AS names(name)
        ) sequences WHERE value IS NOT NULL;

    FOR item IN SELECT * FROM tb_activity_uuid_foreign_keys LOOP
        EXECUTE format('ALTER TABLE public.event_logs DROP CONSTRAINT %I', item.name);
    END LOOP;
    FOREACH table_name IN ARRAY ARRAY['assets', 'sessions', 'event_logs'] LOOP
        EXECUTE format('ALTER TABLE public.%I ALTER COLUMN id DROP IDENTITY IF EXISTS', table_name);
        EXECUTE format('ALTER TABLE public.%I ALTER COLUMN id DROP DEFAULT', table_name);
    END LOOP;

    ALTER TABLE public.assets ALTER COLUMN id TYPE uuid USING pg_temp.tb_activity_uuid('asset', id);
    ALTER TABLE public.sessions ALTER COLUMN id TYPE uuid USING pg_temp.tb_activity_uuid('session', id);
    ALTER TABLE public.event_logs ALTER COLUMN id TYPE uuid USING pg_temp.tb_activity_uuid('event', id);
    ALTER TABLE public.event_logs ALTER COLUMN sessionsid TYPE uuid USING pg_temp.tb_activity_uuid('session', sessionsid);
    FOREACH table_name IN ARRAY ARRAY['assets', 'sessions', 'event_logs'] LOOP
        EXECUTE format('ALTER TABLE public.%I ALTER COLUMN id SET DEFAULT gen_random_uuid()', table_name);
    END LOOP;
    FOR item IN SELECT * FROM tb_activity_uuid_foreign_keys LOOP
        EXECUTE format('ALTER TABLE public.event_logs ADD CONSTRAINT %I %s', item.name, item.definition);
    END LOOP;

    WITH rewritten AS MATERIALIZED (
        SELECT id, pg_temp.tb_activity_payload(event_type, payload::jsonb) AS value FROM public.event_logs
    )
    UPDATE public.event_logs e SET payload = rewritten.value::json
    FROM rewritten WHERE e.id = rewritten.id AND e.payload::jsonb IS DISTINCT FROM rewritten.value;

    -- Only sequences owned by the converted ID columns are retired; RESTRICT protects other dependents.
    FOR item IN SELECT sequence_oid FROM tb_activity_uuid_sequences LOOP
        IF EXISTS (SELECT 1 FROM pg_class WHERE oid = item.sequence_oid) THEN
            EXECUTE format('DROP SEQUENCE %s RESTRICT', item.sequence_oid::regclass);
        END IF;
    END LOOP;
END;
$migration$;

SELECT entity, legacy_id, uuid_id FROM tb_activity_uuid_map ORDER BY entity, legacy_id;
DROP FUNCTION pg_temp.tb_activity_payload(text, jsonb);
DROP FUNCTION pg_temp.tb_asset_uuid(jsonb);
DROP FUNCTION pg_temp.tb_activity_uuid(text, bigint);
COMMIT;
