BEGIN;
SET LOCAL lock_timeout = '5s';

LOCK TABLE public.class_rooms_teachers IN SHARE ROW EXCLUSIVE MODE;

DO $ownership$
BEGIN
    IF EXISTS (
        SELECT class_roomsid FROM public.class_rooms_teachers
        GROUP BY class_roomsid HAVING count(*) > 1
    ) THEN
        RAISE EXCEPTION 'Some classes have multiple teachers; no ownership changes were applied.'
            USING ERRCODE = '23505',
                HINT = 'Resolve ownership explicitly for each affected class, then rerun this migration.';
    END IF;
END;
$ownership$;

CREATE UNIQUE INDEX IF NOT EXISTS class_rooms_teachers_one_teacher_per_class
    ON public.class_rooms_teachers (class_roomsid);

DO $index_check$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_index i
        JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attname = 'class_roomsid'
        WHERE i.indexrelid = 'public.class_rooms_teachers_one_teacher_per_class'::regclass
            AND i.indrelid = 'public.class_rooms_teachers'::regclass
            AND i.indisunique AND i.indisvalid AND i.indisready
            AND i.indnkeyatts = 1 AND i.indkey[0] = a.attnum
            AND i.indpred IS NULL AND i.indexprs IS NULL
    ) THEN
        RAISE EXCEPTION 'The existing ownership index does not enforce one teacher per class.';
    END IF;
END;
$index_check$;

COMMIT;
