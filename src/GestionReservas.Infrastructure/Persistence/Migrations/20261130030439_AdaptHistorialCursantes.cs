using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionReservas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdaptHistorialCursantes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Control previo: una cantidad negativa no se corrige sola; se detiene sin cambiar nada.
            migrationBuilder.Sql(@"
DO $$
DECLARE
    detalle text;
BEGIN
    SELECT string_agg(""Id""::text, ', ' ORDER BY ""Id"") INTO detalle
      FROM ""HistorialesMatricula"" WHERE ""CantidadAlumnosPresentes"" < 0;
    IF detalle IS NOT NULL THEN
        RAISE EXCEPTION 'AdaptHistorialCursantes no puede continuar. Corregí estos datos y volvé a ejecutarla: [Registros con cantidad negativa] %', detalle;
    END IF;
END $$;");

            migrationBuilder.DropForeignKey(
                name: "FK_HistorialesMatricula_Comisiones_ComisionId",
                table: "HistorialesMatricula");

            migrationBuilder.DropIndex(
                name: "IX_HistorialesMatricula_ComisionId",
                table: "HistorialesMatricula");

            // 2. FechaRegistro se separa en dos: la fecha del dato (día de la facultad) y el momento de carga.
            migrationBuilder.AddColumn<DateOnly>(
                name: "FechaDato",
                table: "HistorialesMatricula",
                type: "date",
                nullable: true);

            migrationBuilder.Sql(@"
UPDATE ""HistorialesMatricula""
   SET ""FechaDato"" = (""FechaRegistro"" AT TIME ZONE 'America/Argentina/Buenos_Aires')::date;");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "FechaDato",
                table: "HistorialesMatricula",
                type: "date",
                nullable: false,
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);

            // En las filas anteriores no se conoce el momento de carga: queda el valor de FechaRegistro.
            migrationBuilder.RenameColumn(
                name: "FechaRegistro",
                table: "HistorialesMatricula",
                newName: "FechaCarga");

            // 3. El renombre conserva los valores; la columna pasa a significar "siguen cursando".
            migrationBuilder.RenameColumn(
                name: "CantidadAlumnosPresentes",
                table: "HistorialesMatricula",
                newName: "CantidadCursantes");

            migrationBuilder.CreateIndex(
                name: "IX_HistorialesMatricula_ComisionId_FechaDato_Id",
                table: "HistorialesMatricula",
                columns: new[] { "ComisionId", "FechaDato", "Id" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_HistorialMatricula_CursantesNoNegativos",
                table: "HistorialesMatricula",
                sql: "\"CantidadCursantes\" >= 0");

            migrationBuilder.AddForeignKey(
                name: "FK_HistorialesMatricula_Comisiones_ComisionId",
                table: "HistorialesMatricula",
                column: "ComisionId",
                principalTable: "Comisiones",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HistorialesMatricula_Comisiones_ComisionId",
                table: "HistorialesMatricula");

            migrationBuilder.DropIndex(
                name: "IX_HistorialesMatricula_ComisionId_FechaDato_Id",
                table: "HistorialesMatricula");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HistorialMatricula_CursantesNoNegativos",
                table: "HistorialesMatricula");

            // El esquema anterior tiene una sola fecha, que significaba la del dato. Donde las dos difieren
            // (cargas retroactivas) se conserva la fecha del dato y se pierde el momento de carga.
            migrationBuilder.Sql(@"
UPDATE ""HistorialesMatricula""
   SET ""FechaCarga"" = ""FechaDato""::timestamp AT TIME ZONE 'America/Argentina/Buenos_Aires'
 WHERE (""FechaCarga"" AT TIME ZONE 'America/Argentina/Buenos_Aires')::date <> ""FechaDato"";");

            migrationBuilder.DropColumn(
                name: "FechaDato",
                table: "HistorialesMatricula");

            migrationBuilder.RenameColumn(
                name: "FechaCarga",
                table: "HistorialesMatricula",
                newName: "FechaRegistro");

            migrationBuilder.RenameColumn(
                name: "CantidadCursantes",
                table: "HistorialesMatricula",
                newName: "CantidadAlumnosPresentes");

            migrationBuilder.CreateIndex(
                name: "IX_HistorialesMatricula_ComisionId",
                table: "HistorialesMatricula",
                column: "ComisionId");

            migrationBuilder.AddForeignKey(
                name: "FK_HistorialesMatricula_Comisiones_ComisionId",
                table: "HistorialesMatricula",
                column: "ComisionId",
                principalTable: "Comisiones",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
