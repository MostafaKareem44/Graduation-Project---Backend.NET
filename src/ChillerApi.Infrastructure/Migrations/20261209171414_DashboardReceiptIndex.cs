using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChillerApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DashboardReceiptIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_SensorReadings_Source_RunScope_DeviceId_ReceivedAt",
                schema: "chiller",
                table: "SensorReadings",
                columns: new[] { "Source", "RunScope", "DeviceId", "ReceivedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SensorReadings_Source_RunScope_DeviceId_ReceivedAt",
                schema: "chiller",
                table: "SensorReadings");
        }
    }
}
