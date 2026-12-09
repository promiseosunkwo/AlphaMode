using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddKnockoutQualification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                SET ANSI_NULLS ON;
                SET ANSI_PADDING ON;
                SET ANSI_WARNINGS ON;
                SET ARITHABORT ON;
                SET CONCAT_NULL_YIELDS_NULL ON;
                SET QUOTED_IDENTIFIER ON;
                SET NUMERIC_ROUNDABORT OFF;
                """);

            migrationBuilder.AddColumn<DateTime>(
                name: "QualificationFinalizedAtUtc",
                table: "TournamentStages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualificationShortfall",
                table: "TournamentStages",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QualifiedFromStageId",
                table: "TournamentStageParticipants",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QualifiedInRoundId",
                table: "TournamentStageParticipants",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QualificationDispute",
                table: "Matches",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QualificationRoundId",
                table: "Matches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualificationSlot",
                table: "Matches",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QualificationStageId",
                table: "Matches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_TournamentStageParticipants_TournamentId_StageId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "TournamentId", "StageId", "RegistrationId" });

            migrationBuilder.CreateTable(
                name: "QualificationExclusions",
                columns: table => new
                {
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Disqualified = table.Column<bool>(type: "bit", nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualificationExclusions", x => new { x.StageId, x.RegistrationId });
                    table.ForeignKey(
                        name: "FK_QualificationExclusions_TournamentStageParticipants_StageId_RegistrationId",
                        columns: x => new { x.StageId, x.RegistrationId },
                        principalTable: "TournamentStageParticipants",
                        principalColumns: new[] { "StageId", "RegistrationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualificationRounds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    PreparedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PreparedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PublishedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualificationRounds", x => x.Id);
                    table.UniqueConstraint("AK_QualificationRounds_StageId_Id", x => new { x.StageId, x.Id });
                    table.UniqueConstraint("AK_QualificationRounds_TournamentId_StageId_Id", x => new { x.TournamentId, x.StageId, x.Id });
                    table.CheckConstraint("CK_QualificationRounds_Number", "[Number] > 0");
                    table.ForeignKey(
                        name: "FK_QualificationRounds_TournamentStages_TournamentId_StageId",
                        columns: x => new { x.TournamentId, x.StageId },
                        principalTable: "TournamentStages",
                        principalColumns: new[] { "TournamentId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualificationAssignments",
                columns: table => new
                {
                    RoundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    MatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MatchSide = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualificationAssignments", x => new { x.RoundId, x.RegistrationId });
                    table.UniqueConstraint("AK_QualificationAssignments_StageId_RoundId_RegistrationId", x => new { x.StageId, x.RoundId, x.RegistrationId });
                    table.CheckConstraint("CK_QualificationAssignments_Side", "[Position] > 0 AND (([MatchId] IS NULL AND [MatchSide] IS NULL) OR ([MatchId] IS NOT NULL AND [MatchSide] IS NOT NULL AND [MatchSide] IN (1,2)))");
                    table.ForeignKey(
                        name: "FK_QualificationAssignments_Matches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "Matches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualificationAssignments_QualificationRounds_StageId_RoundId",
                        columns: x => new { x.StageId, x.RoundId },
                        principalTable: "QualificationRounds",
                        principalColumns: new[] { "StageId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualificationAssignments_TournamentStageParticipants_StageId_RegistrationId",
                        columns: x => new { x.StageId, x.RegistrationId },
                        principalTable: "TournamentStageParticipants",
                        principalColumns: new[] { "StageId", "RegistrationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStageParticipants_QualifiedFromStageId_QualifiedInRoundId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "QualifiedFromStageId", "QualifiedInRoundId", "RegistrationId" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStageParticipants_TournamentId_QualifiedFromStageId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "TournamentId", "QualifiedFromStageId", "RegistrationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Matches_QualificationAssignmentOwner",
                table: "Matches",
                columns: new[] { "QualificationStageId", "QualificationRoundId", "Id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Matches_QualificationRoundId_QualificationSlot",
                table: "Matches",
                columns: new[] { "QualificationRoundId", "QualificationSlot" },
                unique: true,
                filter: "[QualificationRoundId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_QualificationStageId_QualificationRoundId_Status",
                table: "Matches",
                columns: new[] { "QualificationStageId", "QualificationRoundId", "Status" },
                filter: "[QualificationStageId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_TournamentId_QualificationStageId_QualificationRoundId",
                table: "Matches",
                columns: new[] { "TournamentId", "QualificationStageId", "QualificationRoundId" });

            // The nullable match columns remain optional for legacy rows. SQL Server can
            // enforce this ownership FK using the unique index without an EF alternate key.
            migrationBuilder.AddForeignKey(
                name: "FK_QualificationAssignments_Matches_QualificationOwner",
                table: "QualificationAssignments",
                columns: new[] { "StageId", "RoundId", "MatchId" },
                principalTable: "Matches",
                principalColumns: new[] { "QualificationStageId", "QualificationRoundId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Matches_Qualification",
                table: "Matches",
                sql: "([QualificationRoundId] IS NULL AND [QualificationStageId] IS NULL AND [QualificationSlot] IS NULL AND [QualificationDispute] IS NULL) OR ([QualificationRoundId] IS NOT NULL AND [QualificationStageId] IS NOT NULL AND [TournamentId] IS NOT NULL AND [QualificationSlot] IS NOT NULL AND [QualificationSlot] > 0 AND [IsRanked] = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_QualificationAssignments_MatchId_MatchSide",
                table: "QualificationAssignments",
                columns: new[] { "MatchId", "MatchSide" },
                unique: true,
                filter: "[MatchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QualificationAssignments_RoundId_Position",
                table: "QualificationAssignments",
                columns: new[] { "RoundId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualificationAssignments_StageId_RegistrationId",
                table: "QualificationAssignments",
                columns: new[] { "StageId", "RegistrationId" });

            migrationBuilder.CreateIndex(
                name: "IX_QualificationRounds_StageId_Number",
                table: "QualificationRounds",
                columns: new[] { "StageId", "Number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_QualificationRounds_TournamentId_QualificationStageId_QualificationRoundId",
                table: "Matches",
                columns: new[] { "TournamentId", "QualificationStageId", "QualificationRoundId" },
                principalTable: "QualificationRounds",
                principalColumns: new[] { "TournamentId", "StageId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TournamentStageParticipants_QualificationAssignments_QualifiedFromStageId_QualifiedInRoundId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "QualifiedFromStageId", "QualifiedInRoundId", "RegistrationId" },
                principalTable: "QualificationAssignments",
                principalColumns: new[] { "StageId", "RoundId", "RegistrationId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TournamentStageParticipants_TournamentStageParticipants_TournamentId_QualifiedFromStageId_RegistrationId",
                table: "TournamentStageParticipants",
                columns: new[] { "TournamentId", "QualifiedFromStageId", "RegistrationId" },
                principalTable: "TournamentStageParticipants",
                principalColumns: new[] { "TournamentId", "StageId", "RegistrationId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.QualificationRounds)
                    OR EXISTS (SELECT 1 FROM dbo.QualificationExclusions)
                    OR EXISTS (SELECT 1 FROM dbo.TournamentStages
                               WHERE QualificationFinalizedAtUtc IS NOT NULL OR QualificationShortfall IS NOT NULL)
                    THROW 51002, 'Qualification activity exists. Preserve its history before rolling back.', 1;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_Matches_QualificationRounds_TournamentId_QualificationStageId_QualificationRoundId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_TournamentStageParticipants_QualificationAssignments_QualifiedFromStageId_QualifiedInRoundId_RegistrationId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropForeignKey(
                name: "FK_TournamentStageParticipants_TournamentStageParticipants_TournamentId_QualifiedFromStageId_RegistrationId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropTable(
                name: "QualificationAssignments");

            migrationBuilder.DropTable(
                name: "QualificationExclusions");

            migrationBuilder.DropTable(
                name: "QualificationRounds");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_TournamentStageParticipants_TournamentId_StageId_RegistrationId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropIndex(
                name: "IX_TournamentStageParticipants_QualifiedFromStageId_QualifiedInRoundId_RegistrationId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropIndex(
                name: "IX_TournamentStageParticipants_TournamentId_QualifiedFromStageId_RegistrationId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropIndex(
                name: "IX_Matches_QualificationAssignmentOwner",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_QualificationRoundId_QualificationSlot",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_QualificationStageId_QualificationRoundId_Status",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_TournamentId_QualificationStageId_QualificationRoundId",
                table: "Matches");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Matches_Qualification",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "QualificationFinalizedAtUtc",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "QualificationShortfall",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "QualifiedFromStageId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropColumn(
                name: "QualifiedInRoundId",
                table: "TournamentStageParticipants");

            migrationBuilder.DropColumn(
                name: "QualificationDispute",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "QualificationRoundId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "QualificationSlot",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "QualificationStageId",
                table: "Matches");


        }
    }
}
