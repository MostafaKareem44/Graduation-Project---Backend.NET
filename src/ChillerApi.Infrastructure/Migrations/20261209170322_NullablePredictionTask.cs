using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChillerApi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NullablePredictionTask : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "TaskType",
                schema: "chiller",
                table: "Predictions",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.Sql("UPDATE chiller.Predictions SET TaskType = NULL WHERE ModelVersionId = N'unavailable';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "TaskType",
                schema: "chiller",
                table: "Predictions",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }
    }
}
