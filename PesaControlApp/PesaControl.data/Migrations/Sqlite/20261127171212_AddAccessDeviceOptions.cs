using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PesaControl.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddAccessDeviceOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<ushort>(
                name: "GreenCoilAddress",
                table: "TrafficLightConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: (ushort)0);

            migrationBuilder.AddColumn<string>(
                name: "OutputMode",
                table: "TrafficLightConfigs",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "Coils");

            migrationBuilder.AddColumn<ushort>(
                name: "RedCoilAddress",
                table: "TrafficLightConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: (ushort)0);

            migrationBuilder.AddColumn<ushort>(
                name: "CloseCoilAddress",
                table: "BarrierConfigs",
                type: "INTEGER",
                nullable: false,
                defaultValue: (ushort)0);

            migrationBuilder.AddColumn<int>(
                name: "PulseMs",
                table: "BarrierConfigs",
                type: "INTEGER",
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
