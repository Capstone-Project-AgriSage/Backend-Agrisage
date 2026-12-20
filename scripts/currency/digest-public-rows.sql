-- Entire original rows, not only numeric columns. Read-only; no customer data leaves the DB.
CREATE TEMP TABLE currency_row_hashes(relation text, rows bigint, digest text);
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
DO $$
DECLARE t record; n bigint; digest text;
BEGIN
  FOR t IN SELECT table_name FROM information_schema.tables
      WHERE table_schema='public' AND table_type='BASE TABLE' ORDER BY table_name
  LOOP
    EXECUTE format('SELECT count(*),md5(coalesce(string_agg(md5(to_jsonb(r)::text),'''' ORDER BY to_jsonb(r)::text),'''')) FROM public.%I r',t.table_name)
      INTO n,digest;
    INSERT INTO currency_row_hashes VALUES(t.table_name,n,digest);
  END LOOP;
END $$;
SELECT jsonb_pretty(jsonb_agg(to_jsonb(h) ORDER BY relation)) FROM currency_row_hashes h;
ROLLBACK;
