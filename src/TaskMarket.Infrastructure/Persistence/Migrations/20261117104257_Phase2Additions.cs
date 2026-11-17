using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase2Additions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tasks_CustomerAccountId",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_DirectOffers_ContractorAccountId_UpdatedAtUtc",
                table: "DirectOffers");

            migrationBuilder.DropIndex(
                name: "IX_Bids_ContractorAccountId_UpdatedAtUtc",
                table: "Bids");

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAtUtc",
                table: "UserAccounts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "UserAccounts",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LastName",
                table: "UserAccounts",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PhoneNumber",
                table: "UserAccounts",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "UserAccounts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "AddressDetails",
                table: "Tasks",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Budget",
                table: "Tasks",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Building",
                table: "Tasks",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAtUtc",
                table: "Tasks",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Street",
                table: "Tasks",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "Tasks",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "DirectOffers",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "DirectOfferRounds",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAtUtc",
                table: "ContractorProfiles",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "ContractorProfiles",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "VerificationDocumentUrls",
                table: "ContractorProfiles",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAtUtc",
                table: "ChatChannels",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "Bids",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "BidRounds",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            // D-058: existing rows get their real creation time instead of 0001-01-01.
            migrationBuilder.Sql("UPDATE [UserAccounts] SET [CreatedAtUtc] = [RegisteredAtUtc], [UpdatedAtUtc] = COALESCE([ConfirmedAtUtc], [RegisteredAtUtc])");
            migrationBuilder.Sql("UPDATE [ContractorProfiles] SET [CreatedAtUtc] = [SubmittedAtUtc], [UpdatedAtUtc] = COALESCE([ActivatedAtUtc], [RejectedAtUtc], [VerifiedAtUtc], [SubmittedAtUtc])");
            migrationBuilder.Sql("UPDATE [Tasks] SET [UpdatedAtUtc] = [CreatedAtUtc]");
            migrationBuilder.Sql("UPDATE [JobContracts] SET [CreatedAtUtc] = [HiredAtUtc], [UpdatedAtUtc] = [HiredAtUtc]");
            migrationBuilder.Sql("UPDATE c SET [UpdatedAtUtc] = COALESCE((SELECT MAX(m.[SentAtUtc]) FROM [ChatMessages] m WHERE m.[ChatChannelId] = c.[Id]), c.[CreatedAtUtc]) FROM [ChatChannels] c");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CustomerAccountId_CreatedAtUtc",
                table: "Tasks",
                columns: new[] { "CustomerAccountId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DirectOffers_ContractorAccountId_CreatedAtUtc",
                table: "DirectOffers",
                columns: new[] { "ContractorAccountId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Bids_ContractorAccountId_CreatedAtUtc",
                table: "Bids",
                columns: new[] { "ContractorAccountId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tasks_CustomerAccountId_CreatedAtUtc",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_DirectOffers_ContractorAccountId_CreatedAtUtc",
                table: "DirectOffers");

            migrationBuilder.DropIndex(
                name: "IX_Bids_ContractorAccountId_CreatedAtUtc",
                table: "Bids");

            migrationBuilder.DropColumn(
                name: "CreatedAtUtc",
                table: "UserAccounts");

            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "UserAccounts");

            migrationBuilder.DropColumn(
                name: "LastName",
                table: "UserAccounts");

            migrationBuilder.DropColumn(
                name: "PhoneNumber",
                table: "UserAccounts");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "UserAccounts");

            migrationBuilder.DropColumn(
                name: "AddressDetails",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "Budget",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "Building",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "CancelledAtUtc",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "Street",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "CreatedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "DirectOffers");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "DirectOfferRounds");

            migrationBuilder.DropColumn(
                name: "CreatedAtUtc",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "VerificationDocumentUrls",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "ChatChannels");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "Bids");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "BidRounds");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CustomerAccountId",
                table: "Tasks",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_DirectOffers_ContractorAccountId_UpdatedAtUtc",
                table: "DirectOffers",
                columns: new[] { "ContractorAccountId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Bids_ContractorAccountId_UpdatedAtUtc",
                table: "Bids",
                columns: new[] { "ContractorAccountId", "UpdatedAtUtc" });
        }
    }
}
