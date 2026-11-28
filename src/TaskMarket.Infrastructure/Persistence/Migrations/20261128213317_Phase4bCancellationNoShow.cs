using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase4bCancellationNoShow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAtUtc",
                table: "Tasks",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NoShowAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartWorkReminderSentAtUtc",
                table: "JobContracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ContractorShareAmount",
                table: "EscrowPayments",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundAmount",
                table: "EscrowPayments",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RefundKind",
                table: "EscrowPayments",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CustomerWallets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Balance = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerWallets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerWallets_UserAccounts_CustomerAccountId",
                        column: x => x.CustomerAccountId,
                        principalTable: "UserAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DiscountCredits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerWalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscountCredits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiscountCredits_CustomerWallets_CustomerWalletId",
                        column: x => x.CustomerWalletId,
                        principalTable: "CustomerWallets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DiscountCredits_JobContracts_JobContractId",
                        column: x => x.JobContractId,
                        principalTable: "JobContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerWallets_CustomerAccountId",
                table: "CustomerWallets",
                column: "CustomerAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DiscountCredits_CustomerWalletId",
                table: "DiscountCredits",
                column: "CustomerWalletId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscountCredits_JobContractId",
                table: "DiscountCredits",
                column: "JobContractId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiscountCredits");

            migrationBuilder.DropTable(
                name: "CustomerWallets");

            migrationBuilder.DropColumn(
                name: "ClosedAtUtc",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "CancelledAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "NoShowAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "StartWorkReminderSentAtUtc",
                table: "JobContracts");

            migrationBuilder.DropColumn(
                name: "ContractorShareAmount",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "RefundAmount",
                table: "EscrowPayments");

            migrationBuilder.DropColumn(
                name: "RefundKind",
                table: "EscrowPayments");
        }
    }
}
