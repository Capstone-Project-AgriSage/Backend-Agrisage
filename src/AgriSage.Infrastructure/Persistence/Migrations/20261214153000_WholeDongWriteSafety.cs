using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.Infrastructure.Persistence.Migrations;

// Preserve historical amounts, numeric(18,2) capacity and numeric(20,6) internal costs.
// New/changed money values must be whole dong; unrelated updates to legacy history remain possible.
[DbContext(typeof(AgriSageDbContext))]
[Migration("20261214153000_WholeDongWriteSafety")]
public sealed class WholeDongWriteSafety : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION agrisage_validate_whole_vnd() RETURNS trigger LANGUAGE plpgsql AS $body$
        DECLARE field text; value numeric;
        BEGIN
          FOREACH field IN ARRAY TG_ARGV LOOP
            IF TG_OP = 'UPDATE' THEN
              IF to_jsonb(NEW)->field IS NOT DISTINCT FROM to_jsonb(OLD)->field THEN CONTINUE; END IF;
            END IF;
            value := (to_jsonb(NEW)->>field)::numeric;
            IF value IS NOT NULL AND (value::text IN ('NaN','Infinity','-Infinity') OR value <> trunc(value)) THEN
              RAISE EXCEPTION '%.% must be whole VND', TG_TABLE_NAME, field USING ERRCODE = '23514';
            END IF;
          END LOOP;
          RETURN NEW;
        END $body$;
        DO $body$
        DECLARE t record;
        BEGIN
          FOR t IN SELECT table_schema,table_name,string_agg(quote_literal(column_name),',' ORDER BY column_name) AS args
            FROM information_schema.columns WHERE table_schema=current_schema() AND data_type='numeric'
              AND numeric_scale=2 AND numeric_precision IN (18,14)
            GROUP BY table_schema,table_name
          LOOP
            EXECUTE format('CREATE TRIGGER whole_vnd_write BEFORE INSERT OR UPDATE ON %I.%I FOR EACH ROW EXECUTE FUNCTION agrisage_validate_whole_vnd(%s)', t.table_schema,t.table_name,t.args);
          END LOOP;
        END $body$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $body$
        DECLARE t record;
        BEGIN
          FOR t IN SELECT event_object_schema,event_object_table FROM information_schema.triggers
            WHERE trigger_name='whole_vnd_write' AND event_object_schema=current_schema()
            GROUP BY event_object_schema,event_object_table
          LOOP
            EXECUTE format('DROP TRIGGER whole_vnd_write ON %I.%I',t.event_object_schema,t.event_object_table);
          END LOOP;
        END $body$;
        DROP FUNCTION agrisage_validate_whole_vnd();
        """);
}
