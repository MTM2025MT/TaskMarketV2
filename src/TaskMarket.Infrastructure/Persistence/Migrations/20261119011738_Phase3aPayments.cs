using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase3aPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "HireCancelledAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaymentDueAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // Contracts from Phase 2 get the default 24 h window (spec section 10, D-076).
            migrationBuilder.Sql("UPDATE [JobContracts] SET [PaymentDueAtUtc] = DATEADD(hour, 24, [HiredAtUtc])");

            migrationBuilder.CreateTable(
                name: "EscrowPayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    AuthorizationAttempt = table.Column<int>(type: "int", nullable: false),
                    GatewayAuthorizationReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    GatewayCaptureReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastFailureCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AuthorizedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FundedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EscrowPayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EscrowPayments_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EscrowPayments_UserAccounts_CustomerAccountId",
                        column: x => x.CustomerAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_ContractorAccountId_CreatedAtUtc",
                table: "JobContracts",
                columns: new[] { "ContractorAccountId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_JobContracts_CustomerAccountId_CreatedAtUtc",
                table: "JobContracts",
                columns: new[] { "CustomerAccountId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EscrowPayments_CustomerAccountId",
                table: "EscrowPayments",
                column: "CustomerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_EscrowPayments_JobContractId",
                table: "EscrowPayments",
                column: "JobContractId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EscrowPayments");

            migrationBuilder.DropIndex(
                name: "IX_JobContracts_ContractorAccountId_CreatedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropIndex(
                name: "IX_JobContracts_CustomerAccountId_CreatedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "HireCancelledAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "PaymentDueAtUtc",
                table: "JobContracts");
        }
    }
}
