using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase2SkillsAndChat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // D-064: messages are independent rows; concurrent senders must not conflict on the channel.
            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ChatChannels");

            migrationBuilder.CreateTable(
                name: "ContractorSkills",
                columns: table => new
                {
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CategoryId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractorSkills", x => new { x.ContractorProfileId, x.CategoryId });
                    table.ForeignKey(
                        name: "FK_ContractorSkills_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ContractorSkills_ServiceCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "ServiceCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContractorSkills_CategoryId_ContractorProfileId",
                table: "ContractorSkills",
                columns: new[] { "CategoryId", "ContractorProfileId" });

            // D-063: copy the skills out of the JSON column before dropping it.
            migrationBuilder.Sql("""
                INSERT INTO [ContractorSkills] ([ContractorProfileId], [CategoryId])
                SELECT DISTINCT p.[Id], c.[Id]
                FROM [ContractorProfiles] p
                CROSS APPLY OPENJSON(p.[CategoryIds]) WITH ([CategoryId] int '$') j
                INNER JOIN [ServiceCategories] c ON c.[Id] = j.[CategoryId];
                """);

            migrationBuilder.DropColumn(
                name: "CategoryIds",
                table: "ContractorProfiles");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CategoryIds",
                table: "ContractorProfiles",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.Sql("""
                UPDATE p
                SET [CategoryIds] = '[' + s.[Ids] + ']'
                FROM [ContractorProfiles] p
                CROSS APPLY (
                    SELECT STRING_AGG(CAST(cs.[CategoryId] AS nvarchar(max)), ',') WITHIN GROUP (ORDER BY cs.[CategoryId]) AS [Ids]
                    FROM [ContractorSkills] cs
                    WHERE cs.[ContractorProfileId] = p.[Id]) s
                WHERE s.[Ids] IS NOT NULL;
                """);

            migrationBuilder.DropTable(
                name: "ContractorSkills");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "ChatChannels",
                type: "rowversion",
                rowVersion: true,
                nullable: true);
        }
    }
}
