using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase3aOwnerReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FundedAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GatewayRetryCount",
                table: "EscrowPayments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "GatewayVoidReference",
                table: "EscrowPayments",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NeedsAdmin",
                table: "EscrowPayments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "VoidedAtUtc",
                table: "EscrowPayments",
                type: "datetime2",
                nullable: true);

            // D-079: contracts funded before this migration get their Funded copy, with the same checks as
            // MarkContractFunded (same contract, escrow Funded, amount equals price). Anything else is left for the
            // daily reconciliation to report (D-087).
            migrationBuilder.Sql("""
                UPDATE c
                SET c.Status = 'Funded', c.FundedAtUtc = e.FundedAtUtc
                FROM JobContracts c
                JOIN EscrowPayments e ON e.JobContractId = c.Id
                WHERE c.Status = 'AwaitingPayment' AND e.Status = 'Funded' AND e.Amount = c.Price;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE JobContracts SET Status = 'AwaitingPayment' WHERE Status = 'Funded';");

            migrationBuilder.DropColumn(
                name: "FundedAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "GatewayRetryCount",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "GatewayVoidReference",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "NeedsAdmin",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "VoidedAtUtc",
                table: "EscrowPayments");
        }
    }
}
