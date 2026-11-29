using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase4cDisputesPenalties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_JobContracts_ContractorProfileId",
                table: "JobContracts");

            migrationBuilder.AddColumn<decimal>(
                name: "FineDeducted",
                table: "Payouts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "CancelledByAdminAccountId",
                table: "JobContracts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DisputeContractorPercent",
                table: "JobContracts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisputeOutcome",
                table: "JobContracts",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DisputeResolvedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DisputeWindowEndsAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DisputedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RejectedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PenaltyCount",
                table: "ContractorProfiles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "ContractorProfiles",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SuspendedAtUtc",
                table: "ContractorProfiles",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ContractorFines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PaidAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PaidAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractorFines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContractorFines_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ContractorFines_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ContractorPenalties",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    Level = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    FineAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractorPenalties", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContractorPenalties_ContractorProfiles_ContractorProfileId",
                        column: x => x.ContractorProfileId,
                        principalTable: "ContractorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DisputeTickets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorProfileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ContractorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RaisedBy = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    RaisedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ContractorPercent = table.Column<int>(type: "int", nullable: true),
                    ResolvedByAdminAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ResolutionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DisputeTickets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DisputeTickets_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DisputeEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisputeTicketId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AuthorAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Side = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Urls = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AddedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DisputeEvidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DisputeEvidence_DisputeTickets_DisputeTicketId",
                        column: x => x.DisputeTicketId,
                        principalTable: "DisputeTickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_ContractorProfileId_Status",
                table: "JobContracts",
                columns: new[] { "ContractorProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ContractorFines_ContractorProfileId_Status_CreatedAtUtc",
                table: "ContractorFines",
                columns: new[] { "ContractorProfileId", "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ContractorFines_JobContractId",
                table: "ContractorFines",
                column: "JobContractId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContractorPenalties_ContractorProfileId",
                table: "ContractorPenalties",
                column: "ContractorProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_ContractorPenalties_JobContractId",
                table: "ContractorPenalties",
                column: "JobContractId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DisputeEvidence_DisputeTicketId",
                table: "DisputeEvidence",
                column: "DisputeTicketId");

            migrationBuilder.CreateIndex(
                name: "IX_DisputeTickets_JobContractId",
                table: "DisputeTickets",
                column: "JobContractId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DisputeTickets_Status_CreatedAtUtc",
                table: "DisputeTickets",
                columns: new[] { "Status", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContractorFines");

            migrationBuilder.DropTable(
                name: "ContractorPenalties");

            migrationBuilder.DropTable(
                name: "DisputeEvidence");

            migrationBuilder.DropTable(
                name: "DisputeTickets");

            migrationBuilder.DropIndex(
                name: "IX_JobContracts_ContractorProfileId_Status",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "FineDeducted",
                table: "Payouts");

            migrationBuilder.DropColumn(
                name: "CancelledByAdminAccountId",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "DisputeContractorPercent",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "DisputeOutcome",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "DisputeResolvedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "DisputeWindowEndsAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "DisputedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "RejectedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "PenaltyCount",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ContractorProfiles");

            migrationBuilder.DropColumn(
                name: "SuspendedAtUtc",
                table: "ContractorProfiles");

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_ContractorProfileId",
                table: "JobContracts",
                column: "ContractorProfileId");
        }
    }
}
