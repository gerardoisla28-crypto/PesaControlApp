using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PesaControl.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddMopAxleCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AxleGroups",
                table: "WeighingRecords",
                type: "TEXT",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LegalMaxKg",
                table: "WeighingRecords",
                type: "decimal(18,3)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MopCode",
                table: "WeighingRecords",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OverweightKg",
                table: "WeighingRecords",
                type: "decimal(18,3)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AxleGroups",
                table: "WeighingRecords");

            migrationBuilder.DropColumn(
                name: "LegalMaxKg",
                table: "WeighingRecords");

            migrationBuilder.DropColumn(
                name: "MopCode",
                table: "WeighingRecords");

            migrationBuilder.DropColumn(
                name: "OverweightKg",
                table: "WeighingRecords");
        }
    }
}
