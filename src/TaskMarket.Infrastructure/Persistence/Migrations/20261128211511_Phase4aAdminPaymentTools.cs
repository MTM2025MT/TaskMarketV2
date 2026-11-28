using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase4aAdminPaymentTools : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RefundAttempt",
                table: "EscrowPayments",
                type: "int",
                nullable: false,
                defaultValue: 1); // D-112: existing payments start at attempt 1 (same keys as before)

            migrationBuilder.AddColumn<int>(
                name: "VoidAttempt",
                table: "EscrowPayments",
                type: "int",
                nullable: false,
                defaultValue: 1); // D-112: existing payments start at attempt 1 (same keys as before)

            migrationBuilder.CreateTable(
                name: "PaymentAuditEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EscrowPaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayoutId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Operation = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    FailureCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AdminAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentAuditEntries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAuditEntries_EscrowPaymentId_AtUtc",
                table: "PaymentAuditEntries",
                columns: new[] { "EscrowPaymentId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAuditEntries_PayoutId_AtUtc",
                table: "PaymentAuditEntries",
                columns: new[] { "PayoutId", "AtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaymentAuditEntries");

            migrationBuilder.DropColumn(
                name: "RefundAttempt",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "VoidAttempt",
                table: "EscrowPayments");
        }
    }
}
