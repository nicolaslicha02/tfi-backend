using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GestionReservas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVigenciaAsignaciones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ReemplazaAsignacionId",
                table: "AsignacionesEspacio",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "VigenteDesde",
                table: "AsignacionesEspacio",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "VigenteHasta",
                table: "AsignacionesEspacio",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AsignacionesEspacio_ReemplazaAsignacionId",
                table: "AsignacionesEspacio",
                column: "ReemplazaAsignacionId",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AsignacionEspacio_VigenciaOrdenada",
                table: "AsignacionesEspacio",
                sql: "\"VigenteDesde\" IS NULL OR \"VigenteHasta\" IS NULL OR \"VigenteHasta\" >= \"VigenteDesde\"");

            migrationBuilder.AddForeignKey(
                name: "FK_AsignacionesEspacio_AsignacionesEspacio_ReemplazaAsignacion~",
                table: "AsignacionesEspacio",
                column: "ReemplazaAsignacionId",
                principalTable: "AsignacionesEspacio",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sin estas columnas, el aula anterior y la nueva de cada reubicación pasarían a ocupar todo el
            // período a la vez. Si hay vigencias cargadas, se detiene: hay que restaurar un backup.
            migrationBuilder.Sql(@"
DO $$
DECLARE
    cantidad integer;
BEGIN
    SELECT count(*) INTO cantidad FROM ""AsignacionesEspacio""
     WHERE ""VigenteDesde"" IS NOT NULL OR ""VigenteHasta"" IS NOT NULL;
    IF cantidad > 0 THEN
        RAISE EXCEPTION 'No se puede revertir AddVigenciaAsignaciones: hay % asignaciones con vigencia propia. Para volver atrás, restaurá el backup.', cantidad;
    END IF;
END $$;");

            migrationBuilder.DropForeignKey(
                name: "FK_AsignacionesEspacio_AsignacionesEspacio_ReemplazaAsignacion~",
                table: "AsignacionesEspacio");

            migrationBuilder.DropIndex(
                name: "IX_AsignacionesEspacio_ReemplazaAsignacionId",
                table: "AsignacionesEspacio");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AsignacionEspacio_VigenciaOrdenada",
                table: "AsignacionesEspacio");

            migrationBuilder.DropColumn(
                name: "ReemplazaAsignacionId",
                table: "AsignacionesEspacio");

            migrationBuilder.DropColumn(
                name: "VigenteDesde",
                table: "AsignacionesEspacio");

            migrationBuilder.DropColumn(
                name: "VigenteHasta",
                table: "AsignacionesEspacio");
        }
    }
}
