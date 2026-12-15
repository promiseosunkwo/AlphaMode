using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeagueVacancyRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SupersededAtUtc",
                table: "LeagueQualificationDisputes",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LeagueQualificationVacancyRecoveries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewedRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SupersededDisputeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    SourceFingerprint = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    RecordedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationVacancyRecoveries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationVacancyRecoveries_LeagueQualificationDisputes_SupersededDisputeId",
                        column: x => x.SupersededDisputeId,
                        principalTable: "LeagueQualificationDisputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationVacancyRecoveries_LeagueQualificationRuns_ReviewedRunId",
                        column: x => x.ReviewedRunId,
                        principalTable: "LeagueQualificationRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationVacancyRecoveries_LeagueSeatReservations_ReservationId",
                        column: x => x.ReservationId,
                        principalTable: "LeagueSeatReservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes",
                column: "VacancyReservationId",
                unique: true,
                filter: "[VacancyReservationId] IS NOT NULL AND [SupersededAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationVacancyRecoveries_OperationId",
                table: "LeagueQualificationVacancyRecoveries",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationVacancyRecoveries_ReservationId_RecordedAtUtc_Id",
                table: "LeagueQualificationVacancyRecoveries",
                columns: new[] { "ReservationId", "RecordedAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationVacancyRecoveries_ReviewedRunId",
                table: "LeagueQualificationVacancyRecoveries",
                column: "ReviewedRunId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationVacancyRecoveries_SupersededDisputeId",
                table: "LeagueQualificationVacancyRecoveries",
                column: "SupersededDisputeId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LeagueQualificationVacancyRecoveries");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropColumn(
                name: "SupersededAtUtc",
                table: "LeagueQualificationDisputes");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes",
                column: "VacancyReservationId",
                unique: true,
                filter: "[VacancyReservationId] IS NOT NULL");
        }
    }
}
