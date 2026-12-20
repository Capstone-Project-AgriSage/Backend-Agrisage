using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.Infrastructure.Persistence.Migrations;

// Tighten new/changed transaction writes only. Preserve all original values and cost scales.
[DbContext(typeof(AgriSageDbContext))]
[Migration("20261215090000_ExactClientMoneyWriteSafety")]
public sealed class ExactClientMoneyWriteSafety : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Function(true));
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Function(false));

    private static string Function(bool exactClients) => $$"""
        CREATE OR REPLACE FUNCTION agrisage_validate_whole_vnd() RETURNS trigger LANGUAGE plpgsql AS $body$
        DECLARE field text; value numeric;
        BEGIN
          FOREACH field IN ARRAY TG_ARGV LOOP
            IF TG_OP = 'UPDATE' THEN
              IF to_jsonb(NEW)->field IS NOT DISTINCT FROM to_jsonb(OLD)->field THEN CONTINUE; END IF;
            END IF;
            value := (to_jsonb(NEW)->>field)::numeric;
            IF value IS NOT NULL AND (value::text IN ('NaN','Infinity','-Infinity') OR value <> trunc(value){{(exactClients ? " OR abs(value)>9007199254740991" : "")}}) THEN
              RAISE EXCEPTION '%.% must be whole VND within the supported range', TG_TABLE_NAME, field USING ERRCODE = '23514';
            END IF;
          END LOOP;
          RETURN NEW;
        END $body$;
        """;
}
