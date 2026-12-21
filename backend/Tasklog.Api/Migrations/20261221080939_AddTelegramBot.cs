using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Tasklog.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramBot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BotStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    LinkedChatId = table.Column<long>(type: "bigint", nullable: true),
                    LastUpdateId = table.Column<long>(type: "bigint", nullable: false),
                    LastUpdateAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastMorningBriefOn = table.Column<DateOnly>(type: "date", nullable: true),
                    LastEveningSummaryOn = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BotStates", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "BotStates",
                columns: new[] { "Id", "LastEveningSummaryOn", "LastMorningBriefOn", "LastUpdateAt", "LastUpdateId", "LinkedChatId" },
                values: new object[] { 1, null, null, null, 0L, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BotStates");
        }
    }
}
