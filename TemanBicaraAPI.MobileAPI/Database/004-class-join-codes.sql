BEGIN;
SET LOCAL lock_timeout = '5s';

CREATE TABLE IF NOT EXISTS public.class_join_codes (
    class_roomsid bigint CONSTRAINT class_join_codes_pkey PRIMARY KEY,
    code varchar(8) NOT NULL CONSTRAINT class_join_codes_code_key UNIQUE,
    issued_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    CONSTRAINT class_join_codes_class_roomsid_fkey FOREIGN KEY (class_roomsid)
        REFERENCES public.class_rooms(id) ON DELETE CASCADE,
    CONSTRAINT class_join_codes_code_check CHECK (code ~ '^[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{8}$'),
    CONSTRAINT class_join_codes_expiry_check CHECK (expires_at > issued_at)
);

ALTER TABLE public.class_join_codes ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON public.class_join_codes FROM PUBLIC;
DO $permissions$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'anon') THEN
        REVOKE ALL ON public.class_join_codes FROM anon;
    END IF;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') THEN
        REVOKE ALL ON public.class_join_codes FROM authenticated;
    END IF;
END;
$permissions$;

COMMIT;
