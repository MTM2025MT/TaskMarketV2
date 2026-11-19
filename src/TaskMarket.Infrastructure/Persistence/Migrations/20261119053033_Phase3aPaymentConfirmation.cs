using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase3aPaymentConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmationStartedAtUtc",
                table: "EscrowPayments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GatewayRefundReference",
                table: "EscrowPayments",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundedAtUtc",
                table: "EscrowPayments",
                type: "datetime2",
                nullable: true);

            // D-086: captures that ran out of retries under the previous rule (FundingFailed, NeedsAdmin,
            // capture_outcome_unknown) now wait for confirmation, so the hourly job asks the gateway about them.
            migrationBuilder.Sql("""
                UPDATE EscrowPayments
                SET Status = 'AwaitingConfirmation', NeedsAdmin = 0, LastFailureCode = NULL, ConfirmationStartedAtUtc = UpdatedAtUtc
                WHERE Status = 'FundingFailed' AND NeedsAdmin = 1 AND LastFailureCode = 'capture_outcome_unknown';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE EscrowPayments
                SET Status = 'FundingFailed', NeedsAdmin = 1, LastFailureCode = 'capture_outcome_unknown'
                WHERE Status = 'AwaitingConfirmation';
                """);

            migrationBuilder.DropColumn(
                name: "ConfirmationStartedAtUtc",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "GatewayRefundReference",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "RefundedAtUtc",
                table: "EscrowPayments");
        }
    }
}
