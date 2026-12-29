// SlopTank modification notice: added or changed by SlopTank on 2026-12-26.
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jellyfin.Database.Providers.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddDetachedLinkedChildren : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DetachedLinkedChildren",
                columns: table => new
                {
                    ParentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    MoveKey = table.Column<string>(type: "TEXT", nullable: false),
                    ChildType = table.Column<int>(type: "INTEGER", nullable: false),
                    DateCreated = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DetachedLinkedChildren", x => new { x.ParentId, x.SortOrder, x.MoveKey });
                });

            migrationBuilder.CreateIndex(
                name: "IX_DetachedLinkedChildren_MoveKey",
                table: "DetachedLinkedChildren",
                column: "MoveKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DetachedLinkedChildren");
        }
    }
}
