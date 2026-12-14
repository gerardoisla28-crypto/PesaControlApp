using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PesaControl.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddAccessDeviceOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GreenCoilAddress",
                table: "TrafficLightConfigs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "OutputMode",
                table: "TrafficLightConfigs",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Coils");

            migrationBuilder.AddColumn<int>(
                name: "RedCoilAddress",
                table: "TrafficLightConfigs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CloseCoilAddress",
                table: "BarrierConfigs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PulseMs",
                table: "BarrierConfigs",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GreenCoilAddress",
                table: "TrafficLightConfigs");

            migrationBuilder.DropColumn(
                name: "OutputMode",
                table: "TrafficLightConfigs");

            migrationBuilder.DropColumn(
                name: "RedCoilAddress",
                table: "TrafficLightConfigs");

            migrationBuilder.DropColumn(
                name: "CloseCoilAddress",
                table: "BarrierConfigs");

            migrationBuilder.DropColumn(
                name: "PulseMs",
                table: "BarrierConfigs");
        }
    }
}
