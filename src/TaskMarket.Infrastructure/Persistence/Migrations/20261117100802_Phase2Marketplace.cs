using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase2Marketplace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContractorProfiles_Status",
                table: "ContractorProfiles");

            migrationBuilder.AddColumn<string>(
                name: "CategoryIds",
                table: "ContractorProfiles",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "City",
                table: "ContractorProfiles",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "ServiceCategories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceCategories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Tasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    CategoryId = table.Column<int>(type: "int", nullable: true),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ScheduledDateUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PhotoUrls = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    BiddingRound = table.Column<int>(type: "int", nullable: false),
                    BiddingEndsAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    MatchedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CurrentDirectOfferId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Tasks_ServiceCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "ServiceCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Tasks_UserAccounts_CustomerAccountId",
                        column: x => x.CustomerAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Bids",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    BiddingRound = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ProposedDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastOfferBy = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bids", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Bids_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Bids_Tasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "Tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Bids_UserAccounts_ContractorAccountId",
                        column: x => x.ContractorAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Bids_UserAccounts_CustomerAccountId",
                        column: x => x.CustomerAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ChatChannels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatChannels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatChannels_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChatChannels_Tasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "Tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DirectOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ContractorRespondedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ProposedDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastOfferBy = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DirectOffers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DirectOffers_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DirectOffers_Tasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "Tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DirectOffers_UserAccounts_ContractorAccountId",
                        column: x => x.ContractorAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DirectOffers_UserAccounts_CustomerAccountId",
                        column: x => x.CustomerAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "JobContracts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ScheduledDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    HiredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobContracts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_JobContracts_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_JobContracts_Tasks_TaskId",
                        column: x => x.TaskId,
                        principalTable: "Tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BidRounds",
                columns: table => new
                {
                    Number = table.Column<int>(type: "int", nullable: false),
                    BidId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Side = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ProposedDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsRejected = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BidRounds", x => new { x.BidId, x.Number });
                    table.ForeignKey(
                        name: "FK_BidRounds_Bids_BidId",
                        column: x => x.BidId,
                        principalTable: "Bids",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChatMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChatChannelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SenderAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatMessages_ChatChannels_ChatChannelId",
                        column: x => x.ChatChannelId,
                        principalTable: "ChatChannels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DirectOfferRounds",
                columns: table => new
                {
                    Number = table.Column<int>(type: "int", nullable: false),
                    DirectOfferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Side = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ProposedDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsRejected = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DirectOfferRounds", x => new { x.DirectOfferId, x.Number });
                    table.ForeignKey(
                        name: "FK_DirectOfferRounds_DirectOffers_DirectOfferId",
                        column: x => x.DirectOfferId,
                        principalTable: "DirectOffers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "ServiceCategories",
                columns: new[] { "Id", "Name" },
                values: new object[,]
                {
                    { 1, "Plumbing" },
                    { 2, "Electrical" },
                    { 3, "Cleaning" },
                    { 4, "Painting" },
                    { 5, "Carpentry" },
                    { 6, "Moving" },
                    { 7, "Gardening" },
                    { 8, "Appliance repair" },
                    { 9, "Heating and cooling" },
                    { 10, "Handyman" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContractorProfiles_Status_City",
                table: "ContractorProfiles",
                columns: new[] { "Status", "City" });

            migrationBuilder.CreateIndex(
                name: "IX_Bids_ContractorAccountId_UpdatedAtUtc",
                table: "Bids",
                columns: new[] { "ContractorAccountId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Bids_ContractorProfileId",
                table: "Bids",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_Bids_CustomerAccountId",
                table: "Bids",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "UX_Bids_AcceptedPerRound",
                table: "Bids",
                columns: new[] { "TaskId", "BiddingRound" },
                unique: true,
                filter: "[Status] = 'Accepted'");

            migrationBuilder.CreateIndex(
                name: "UX_Bids_OpenPerContractorAndTask",
                table: "Bids",
                columns: new[] { "TaskId", "ContractorProfileId" },
                unique: true,
                filter: "[Status] IN ('Submitted', 'Countered')");

            migrationBuilder.CreateIndex(
                name: "IX_ChatChannels_ContractorAccountId",
                table: "ChatChannels",
                column: "ContractorAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatChannels_ContractorProfileId",
                table: "ChatChannels",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatChannels_CustomerAccountId",
                table: "ChatChannels",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_ChatChannels_TaskId_CustomerAccountId_ContractorProfileId",
                table: "ChatChannels",
                columns: new[] { "TaskId", "CustomerAccountId", "ContractorProfileId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ChatChannelId_SentAtUtc",
                table: "ChatMessages",
                columns: new[] { "ChatChannelId", "SentAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DirectOffers_ContractorAccountId_UpdatedAtUtc",
                table: "DirectOffers",
                columns: new[] { "ContractorAccountId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DirectOffers_ContractorProfileId",
                table: "DirectOffers",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_DirectOffers_CustomerAccountId",
                table: "DirectOffers",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "UX_DirectOffers_OpenPerTask",
                table: "DirectOffers",
                column: "TaskId",
                unique: true,
                filter: "[Status] IN ('Sent', 'Countered')");

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_ContractorProfileId",
                table: "JobContracts",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_SourceId",
                table: "JobContracts",
                column: "SourceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_TaskId",
                table: "JobContracts",
                column: "TaskId");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceCategories_Name",
                table: "ServiceCategories",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CategoryId",
                table: "Tasks",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CustomerAccountId",
                table: "Tasks",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_Status_CategoryId_City",
                table: "Tasks",
                columns: new[] { "Status", "CategoryId", "City" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BidRounds");

            migrationBuilder.DropTable(
                name: "ChatMessages");

            migrationBuilder.DropTable(
                name: "DirectOfferRounds");

            migrationBuilder.DropTable(
                name: "JobContracts");

            migrationBuilder.DropTable(
                name: "Bids");

            migrationBuilder.DropTable(
                name: "ChatChannels");

            migrationBuilder.DropTable(
                name: "DirectOffers");

            migrationBuilder.DropTable(
                name: "Tasks");

            migrationBuilder.DropTable(
                name: "ServiceCategories");

            migrationBuilder.DropIndex(
                name: "IX_ContractorProfiles_Status_City",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "CategoryIds",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "City",
                table: "ContractorProfiles");

            migrationBuilder.CreateIndex(
                name: "IX_ContractorProfiles_Status",
                table: "ContractorProfiles",
                column: "Status");
        }
    }
}
