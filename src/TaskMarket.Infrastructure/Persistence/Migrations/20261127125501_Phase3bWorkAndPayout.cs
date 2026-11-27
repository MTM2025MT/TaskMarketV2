using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase3bWorkAndPayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAtUtc",
                table: "Tasks",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ApprovedAutomatically",
                table: "JobContracts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "AutoApproveAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RevisionCount",
                table: "JobContracts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "WorkCompletedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "WorkStartedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReleasedAtUtc",
                table: "EscrowPayments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Payouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EscrowPaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GrossAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PlatformFeePercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    PlatformFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Attempt = table.Column<int>(type: "int", nullable: false),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    NeedsAdmin = table.Column<bool>(type: "bit", nullable: false),
                    GatewayReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastFailureCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PaidOutAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payouts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Payouts_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payouts_EscrowPayments_EscrowPaymentId",
                        column: x => x.EscrowPaymentId,
                        principalTable: "EscrowPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payouts_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Reviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Side = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ReviewerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevieweeAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Rating = table.Column<int>(type: "int", nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Reviews_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Reviews_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Payouts_ContractorProfileId",
                table: "Payouts",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_Payouts_EscrowPaymentId",
                table: "Payouts",
                column: "EscrowPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payouts_JobContractId",
                table: "Payouts",
                column: "JobContractId");

            migrationBuilder.CreateIndex(
                name: "IX_Reviews_ContractorProfileId_Side",
                table: "Reviews",
                columns: new[] { "ContractorProfileId", "Side" })
                .Annotation("SqlServer:Include", new[] { "Rating" });

            migrationBuilder.CreateIndex(
                name: "IX_Reviews_JobContractId_Side",
                table: "Reviews",
                columns: new[] { "JobContractId", "Side" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Payouts");

            migrationBuilder.DropTable(
                name: "Reviews");

            migrationBuilder.DropColumn(
                name: "CompletedAtUtc",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "ApprovedAutomatically",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "AutoApproveAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "RevisionCount",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "WorkCompletedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "WorkStartedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "ReleasedAtUtc",
                table: "EscrowPayments");
        }
    }
}
