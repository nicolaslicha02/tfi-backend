using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GestionReservas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPeriodosLectivos : Migration
    {
        // Convierte el texto libre de Cursadas.Periodo al tipo de período (1, 2 o 3 = Anual).
        // Un texto que no se reconoce queda como Anual, que cubre todo el ciclo igual que antes.
        private const string TipoSegunTexto = @"
            CASE
                WHEN lower(regexp_replace(btrim(""Periodo""), '\s+', ' ', 'g')) IN
                     ('1er cuatrimestre', '1er. cuatrimestre', '1° cuatrimestre', '1º cuatrimestre', '1 cuatrimestre', 'primer cuatrimestre') THEN 1
                WHEN lower(regexp_replace(btrim(""Periodo""), '\s+', ' ', 'g')) IN
                     ('2do cuatrimestre', '2do. cuatrimestre', '2° cuatrimestre', '2º cuatrimestre', '2 cuatrimestre', 'segundo cuatrimestre') THEN 2
                ELSE 3
            END";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Control previo: si hay datos que habría que renombrar o descartar, se detiene sin cambiar nada.
            migrationBuilder.Sql($@"
DO $$
DECLARE
    problemas text := '';
    detalle text;
BEGIN
    SELECT string_agg(format('materia %s, ciclo %s: cursadas %s', ""MateriaId"", ""CicloLectivoId"", ids), ' | ')
      INTO detalle
      FROM (SELECT ""MateriaId"", ""CicloLectivoId"", string_agg(""Id""::text, ', ' ORDER BY ""Id"") AS ids
              FROM ""Cursadas""
             GROUP BY ""MateriaId"", ""CicloLectivoId"", ({TipoSegunTexto})
            HAVING count(DISTINCT ""Periodo"") > 1) x;
    IF detalle IS NOT NULL THEN
        problemas := problemas || ' [Cursadas duplicadas con distinto texto de período] ' || detalle;
    END IF;

    SELECT string_agg(format('código %s: comisiones %s', codigo, ids), ' | ')
      INTO detalle
      FROM (SELECT upper(btrim(c.""Codigo"")) AS codigo, string_agg(c.""Id""::text, ', ' ORDER BY c.""Id"") AS ids
              FROM ""Comisiones"" c
              JOIN (SELECT ""Id"", ""MateriaId"", ""CicloLectivoId"", ({TipoSegunTexto}) AS tipo FROM ""Cursadas"") cu
                ON cu.""Id"" = c.""CursadaId""
             GROUP BY cu.""MateriaId"", cu.""CicloLectivoId"", cu.tipo, upper(btrim(c.""Codigo""))
            HAVING count(*) > 1) x;
    IF detalle IS NOT NULL THEN
        problemas := problemas || ' [Códigos de comisión repetidos] ' || detalle;
    END IF;

    SELECT string_agg(""Id""::text, ', ') INTO detalle FROM ""Comisiones"" WHERE ""CantidadInscriptos"" < 0;
    IF detalle IS NOT NULL THEN
        problemas := problemas || ' [Comisiones con inscriptos negativos] ' || detalle;
    END IF;

    SELECT string_agg(""Id""::text, ', ') INTO detalle FROM ""CiclosLectivos""
     WHERE (""FechaFin"" AT TIME ZONE 'UTC')::date < (""FechaInicio"" AT TIME ZONE 'UTC')::date;
    IF detalle IS NOT NULL THEN
        problemas := problemas || ' [Ciclos que terminan antes de empezar] ' || detalle;
    END IF;

    IF problemas <> '' THEN
        RAISE EXCEPTION 'AddPeriodosLectivos no puede continuar. Corregí estos datos y volvé a ejecutarla:%', problemas;
    END IF;
END $$;");

            // 2. Tabla de períodos.
            migrationBuilder.CreateTable(
                name: "PeriodosLectivos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CicloLectivoId = table.Column<int>(type: "integer", nullable: false),
                    Tipo = table.Column<int>(type: "integer", nullable: false),
                    FechaInicio = table.Column<DateOnly>(type: "date", nullable: false),
                    FechaFin = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodosLectivos", x => x.Id);
                    table.UniqueConstraint("AK_PeriodosLectivos_Id_CicloLectivoId", x => new { x.Id, x.CicloLectivoId });
                    table.CheckConstraint("CK_PeriodoLectivo_FechasOrdenadas", "\"FechaFin\" >= \"FechaInicio\"");
                    table.ForeignKey(
                        name: "FK_PeriodosLectivos_CiclosLectivos_CicloLectivoId",
                        column: x => x.CicloLectivoId,
                        principalTable: "CiclosLectivos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // 3. Cada ciclo existente recibe sus tres períodos con las fechas del ciclo, para no cambiar
            //    el comportamiento actual: hoy toda asignación rige el ciclo completo.
            migrationBuilder.Sql(@"
INSERT INTO ""PeriodosLectivos"" (""CicloLectivoId"", ""Tipo"", ""FechaInicio"", ""FechaFin"")
SELECT c.""Id"", t.tipo, (c.""FechaInicio"" AT TIME ZONE 'UTC')::date, (c.""FechaFin"" AT TIME ZONE 'UTC')::date
  FROM ""CiclosLectivos"" c
 CROSS JOIN (VALUES (1), (2), (3)) AS t(tipo)
 ORDER BY c.""Id"", t.tipo;");

            // 4. Cada cursada se asocia a su período. El texto original de Periodo se conserva.
            migrationBuilder.AddColumn<int>(
                name: "PeriodoLectivoId",
                table: "Cursadas",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql($@"
UPDATE ""Cursadas"" cu
   SET ""PeriodoLectivoId"" = p.""Id""
  FROM ""PeriodosLectivos"" p
 WHERE p.""CicloLectivoId"" = cu.""CicloLectivoId""
   AND p.""Tipo"" = ({TipoSegunTexto});");

            // 5. Unifica las cursadas duplicadas idénticas (el control previo descartó las demás).
            //    Primero se mueven las comisiones: borrar una cursada con comisiones las borraría en cascada.
            migrationBuilder.Sql(@"
UPDATE ""Comisiones"" c
   SET ""CursadaId"" = d.conservar
  FROM (SELECT ""Id"", min(""Id"") OVER (PARTITION BY ""MateriaId"", ""PeriodoLectivoId"") AS conservar FROM ""Cursadas"") d
 WHERE c.""CursadaId"" = d.""Id"" AND d.""Id"" <> d.conservar;

DELETE FROM ""Cursadas"" repetida
 USING ""Cursadas"" conservada
 WHERE repetida.""MateriaId"" = conservada.""MateriaId""
   AND repetida.""PeriodoLectivoId"" = conservada.""PeriodoLectivoId""
   AND repetida.""Id"" > conservada.""Id"";");

            migrationBuilder.AlterColumn<int>(
                name: "PeriodoLectivoId",
                table: "Cursadas",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            // 6. Restricciones e índices.
            migrationBuilder.DropIndex(
                name: "IX_Cursadas_MateriaId",
                table: "Cursadas");

            migrationBuilder.CreateIndex(
                name: "IX_Cursadas_MateriaId_PeriodoLectivoId",
                table: "Cursadas",
                columns: new[] { "MateriaId", "PeriodoLectivoId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cursadas_PeriodoLectivoId_CicloLectivoId",
                table: "Cursadas",
                columns: new[] { "PeriodoLectivoId", "CicloLectivoId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Comision_InscriptosNoNegativos",
                table: "Comisiones",
                sql: "\"CantidadInscriptos\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodosLectivos_CicloLectivoId_Tipo",
                table: "PeriodosLectivos",
                columns: new[] { "CicloLectivoId", "Tipo" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Cursadas_PeriodosLectivos_PeriodoLectivoId_CicloLectivoId",
                table: "Cursadas",
                columns: new[] { "PeriodoLectivoId", "CicloLectivoId" },
                principalTable: "PeriodosLectivos",
                principalColumns: new[] { "Id", "CicloLectivoId" },
                onDelete: ReferentialAction.Restrict);

            // Índice funcional: EF no lo modela. Impide códigos repetidos sin renombrar los datos existentes.
            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX \"IX_Comisiones_CursadaId_CodigoNormalizado\" ON \"Comisiones\" (\"CursadaId\", upper(btrim(\"Codigo\")));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Las cursadas duplicadas que se unificaron en Up no se vuelven a separar.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Comisiones_CursadaId_CodigoNormalizado\";");

            migrationBuilder.DropForeignKey(
                name: "FK_Cursadas_PeriodosLectivos_PeriodoLectivoId_CicloLectivoId",
                table: "Cursadas");

            migrationBuilder.DropIndex(
                name: "IX_Cursadas_MateriaId_PeriodoLectivoId",
                table: "Cursadas");

            migrationBuilder.DropIndex(
                name: "IX_Cursadas_PeriodoLectivoId_CicloLectivoId",
                table: "Cursadas");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Comision_InscriptosNoNegativos",
                table: "Comisiones");

            migrationBuilder.DropColumn(
                name: "PeriodoLectivoId",
                table: "Cursadas");

            migrationBuilder.DropTable(
                name: "PeriodosLectivos");

            migrationBuilder.CreateIndex(
                name: "IX_Cursadas_MateriaId",
                table: "Cursadas",
                column: "MateriaId");
        }
    }
}
