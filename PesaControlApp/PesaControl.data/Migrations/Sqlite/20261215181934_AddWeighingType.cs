using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PesaControl.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddWeighingType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSinglePass",
                table: "WeighingRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "WeighingType",
                table: "WeighingRecords",
                type: "TEXT",
                maxLength: 12,
                nullable: false,
                defaultValue: "Reception");

            // Los pesajes anteriores marcados como despacho para SAP pasan a ser despachos; el resto queda como recepción.
            migrationBuilder.Sql("UPDATE \"WeighingRecords\" SET \"WeighingType\" = 'Dispatch' WHERE \"MovementType\" = 'Dispatch';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSinglePass",
                table: "WeighingRecords");

            migrationBuilder.DropColumn(
                name: "WeighingType",
                table: "WeighingRecords");
        }
    }
}
