using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTournamentQualificationFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CheckInClosesUtc",
                table: "Tournaments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CheckInOpensUtc",
                table: "Tournaments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EntryMode",
                table: "Tournaments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_TournamentRegistrations_TournamentId_Id",
                table: "TournamentRegistrations",
                columns: new[] { "TournamentId", "Id" });

            migrationBuilder.CreateTable(
                name: "TournamentStages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Format = table.Column<int>(type: "int", nullable: false),
                    RequiredEntrants = table.Column<int>(type: "int", nullable: true),
                    RosterLockedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ModifiedDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentStages", x => x.Id);
                    table.UniqueConstraint("AK_TournamentStages_TournamentId_Id", x => new { x.TournamentId, x.Id });
                    table.CheckConstraint("CK_TournamentStages_Entrants", "([Kind] = 1 AND [RequiredEntrants] IS NULL) OR ([Kind] = 2 AND [RequiredEntrants] IS NOT NULL AND [RequiredEntrants] >= 2)");
                    table.CheckConstraint("CK_TournamentStages_Ordinal", "[Ordinal] >= 1");
                    table.ForeignKey(
                        name: "FK_TournamentStages_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TournamentStageParticipants",
                columns: table => new
                {
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentStageParticipants", x => new { x.StageId, x.RegistrationId });
                    table.ForeignKey(
                        name: "FK_TournamentStageParticipants_TournamentRegistrations_TournamentId_RegistrationId",
                        columns: x => new { x.TournamentId, x.RegistrationId },
                        principalTable: "TournamentRegistrations",
                        principalColumns: new[] { "TournamentId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentStageParticipants_TournamentStages_TournamentId_StageId",
                        columns: x => new { x.TournamentId, x.StageId },
                        principalTable: "TournamentStages",
                        principalColumns: new[] { "TournamentId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tournaments_QualificationWindows",
                table: "Tournaments",
                sql: "[EntryMode] = 0 OR ([EntryMode] = 1 AND [Format] = 1 AND [RegistrationOpenDate] IS NOT NULL AND [RegistrationDeadline] IS NOT NULL AND [CheckInOpensUtc] IS NOT NULL AND [CheckInClosesUtc] IS NOT NULL AND [RegistrationOpenDate] < [RegistrationDeadline] AND [RegistrationDeadline] <= [CheckInOpensUtc] AND [CheckInOpensUtc] < [CheckInClosesUtc] AND [CheckInClosesUtc] <= [StartDate])");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentRegistrations_TournamentId_Status_CreatedDate_Id",
                table: "TournamentRegistrations",
                columns: new[] { "TournamentId", "Status", "CreatedDate", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStageParticipants_TournamentId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "TournamentId", "RegistrationId" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStageParticipants_TournamentId_StageId",
                table: "TournamentStageParticipants",
                columns: new[] { "TournamentId", "StageId" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStages_Championship",
                table: "TournamentStages",
                column: "TournamentId",
                unique: true,
                filter: "[Kind] = 2");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStages_TournamentId_Ordinal",
                table: "TournamentStages",
                columns: new[] { "TournamentId", "Ordinal" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.Tournaments WHERE EntryMode = 1)
                   OR EXISTS (SELECT 1 FROM dbo.TournamentStages)
                   OR EXISTS (SELECT 1 FROM dbo.TournamentStageParticipants)
                    THROW 51001, 'Qualification data exists. Disable the feature and preserve its data before rolling back.', 1;
                """);

            migrationBuilder.DropTable(
                name: "TournamentStageParticipants");

            migrationBuilder.DropTable(
                name: "TournamentStages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Tournaments_QualificationWindows",
                table: "Tournaments");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_TournamentRegistrations_TournamentId_Id",
                table: "TournamentRegistrations");

            migrationBuilder.DropIndex(
                name: "IX_TournamentRegistrations_TournamentId_Status_CreatedDate_Id",
                table: "TournamentRegistrations");

            migrationBuilder.DropColumn(
                name: "CheckInClosesUtc",
                table: "Tournaments");

            migrationBuilder.DropColumn(
                name: "CheckInOpensUtc",
                table: "Tournaments");

            migrationBuilder.DropColumn(
                name: "EntryMode",
                table: "Tournaments");
        }
    }
}
