using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddChampionshipPersistenceFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ChampionConfirmedAtUtc",
                table: "TournamentStages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChampionRegistrationId",
                table: "TournamentStages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ChampionshipDrawPreparedAtUtc",
                table: "TournamentStages",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChampionshipDrawVersion",
                table: "TournamentStages",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChampionshipSeed",
                table: "TournamentStageParticipants",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ChampionshipDispute",
                table: "Matches",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChampionshipNodeId",
                table: "Matches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChampionshipStageId",
                table: "Matches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ChampionshipExclusions",
                columns: table => new
                {
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChampionshipExclusions", x => new { x.StageId, x.RegistrationId });
                    table.ForeignKey(
                        name: "FK_ChampionshipExclusions_TournamentStageParticipants_StageId_RegistrationId",
                        columns: x => new { x.StageId, x.RegistrationId },
                        principalTable: "TournamentStageParticipants",
                        principalColumns: new[] { "StageId", "RegistrationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ChampionshipRounds",
                columns: table => new
                {
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChampionshipRounds", x => new { x.StageId, x.Number });
                    table.UniqueConstraint("AK_ChampionshipRounds_TournamentId_StageId_Number", x => new { x.TournamentId, x.StageId, x.Number });
                    table.CheckConstraint("CK_ChampionshipRounds_Number", "[Number] BETWEEN 1 AND 7");
                    table.ForeignKey(
                        name: "FK_ChampionshipRounds_TournamentStages_TournamentId_StageId",
                        columns: x => new { x.TournamentId, x.StageId },
                        principalTable: "TournamentStages",
                        principalColumns: new[] { "TournamentId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ChampionshipBracketNodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoundNumber = table.Column<int>(type: "int", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    FirstRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SecondRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FirstPredecessorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SecondPredecessorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChampionshipBracketNodes", x => x.Id);
                    table.UniqueConstraint("AK_ChampionshipBracketNodes_StageId_Id", x => new { x.StageId, x.Id });
                    table.UniqueConstraint("AK_ChampionshipBracketNodes_TournamentId_StageId_RoundNumber_Id", x => new { x.TournamentId, x.StageId, x.RoundNumber, x.Id });
                    table.CheckConstraint("CK_ChampionshipBracketNodes_Inputs", "([RoundNumber] = 1 AND [FirstPredecessorId] IS NULL AND [SecondPredecessorId] IS NULL AND ([FirstRegistrationId] IS NOT NULL OR [SecondRegistrationId] IS NOT NULL) AND ([FirstRegistrationId] IS NULL OR [SecondRegistrationId] IS NULL OR [FirstRegistrationId] <> [SecondRegistrationId])) OR ([RoundNumber] > 1 AND [FirstRegistrationId] IS NULL AND [SecondRegistrationId] IS NULL AND [FirstPredecessorId] IS NOT NULL AND [SecondPredecessorId] IS NOT NULL AND [FirstPredecessorId] <> [SecondPredecessorId] AND [FirstPredecessorId] <> [Id] AND [SecondPredecessorId] <> [Id])");
                    table.CheckConstraint("CK_ChampionshipBracketNodes_Position", "[Position] BETWEEN 1 AND 64");
                    table.ForeignKey(
                        name: "FK_ChampionshipBracketNodes_ChampionshipBracketNodes_StageId_FirstPredecessorId",
                        columns: x => new { x.StageId, x.FirstPredecessorId },
                        principalTable: "ChampionshipBracketNodes",
                        principalColumns: new[] { "StageId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChampionshipBracketNodes_ChampionshipBracketNodes_StageId_SecondPredecessorId",
                        columns: x => new { x.StageId, x.SecondPredecessorId },
                        principalTable: "ChampionshipBracketNodes",
                        principalColumns: new[] { "StageId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChampionshipBracketNodes_ChampionshipRounds_TournamentId_StageId_RoundNumber",
                        columns: x => new { x.TournamentId, x.StageId, x.RoundNumber },
                        principalTable: "ChampionshipRounds",
                        principalColumns: new[] { "TournamentId", "StageId", "Number" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChampionshipBracketNodes_TournamentStageParticipants_StageId_FirstRegistrationId",
                        columns: x => new { x.StageId, x.FirstRegistrationId },
                        principalTable: "TournamentStageParticipants",
                        principalColumns: new[] { "StageId", "RegistrationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ChampionshipBracketNodes_TournamentStageParticipants_StageId_SecondRegistrationId",
                        columns: x => new { x.StageId, x.SecondRegistrationId },
                        principalTable: "TournamentStageParticipants",
                        principalColumns: new[] { "StageId", "RegistrationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStages_Id_ChampionRegistrationId",
                table: "TournamentStages",
                columns: new[] { "Id", "ChampionRegistrationId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_TournamentStages_ChampionConfirmation",
                table: "TournamentStages",
                sql: "([ChampionConfirmedAtUtc] IS NULL AND [ChampionRegistrationId] IS NULL) OR ([Kind] = 2 AND [ChampionConfirmedAtUtc] IS NOT NULL AND [ChampionRegistrationId] IS NOT NULL AND [ChampionshipDrawPreparedAtUtc] IS NOT NULL AND [ChampionConfirmedAtUtc] >= [ChampionshipDrawPreparedAtUtc])");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TournamentStages_ChampionshipDraw",
                table: "TournamentStages",
                sql: "([ChampionshipDrawPreparedAtUtc] IS NULL AND [ChampionshipDrawVersion] IS NULL) OR ([Kind] = 2 AND [ChampionshipDrawPreparedAtUtc] IS NOT NULL AND [ChampionshipDrawVersion] IS NOT NULL AND [ChampionshipDrawVersion] > 0)");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentStageParticipants_StageId_ChampionshipSeed",
                table: "TournamentStageParticipants",
                columns: new[] { "StageId", "ChampionshipSeed" },
                unique: true,
                filter: "[ChampionshipSeed] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TournamentStageParticipants_ChampionshipSeed",
                table: "TournamentStageParticipants",
                sql: "[ChampionshipSeed] IS NULL OR ([ChampionshipSeed] BETWEEN 1 AND 128 AND [QualifiedFromStageId] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_ChampionshipNodeId",
                table: "Matches",
                column: "ChampionshipNodeId",
                unique: true,
                filter: "[ChampionshipNodeId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Matches_TournamentId_ChampionshipStageId_RoundNumber_ChampionshipNodeId",
                table: "Matches",
                columns: new[] { "TournamentId", "ChampionshipStageId", "RoundNumber", "ChampionshipNodeId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Matches_Championship",
                table: "Matches",
                sql: "([ChampionshipStageId] IS NULL AND [ChampionshipNodeId] IS NULL AND [ChampionshipDispute] IS NULL) OR ([ChampionshipStageId] IS NOT NULL AND [ChampionshipNodeId] IS NOT NULL AND [TournamentId] IS NOT NULL AND [QualificationStageId] IS NULL AND [Type] = 1)");

            migrationBuilder.CreateIndex(
                name: "IX_ChampionshipBracketNodes_StageId_FirstPredecessorId",
                table: "ChampionshipBracketNodes",
                columns: new[] { "StageId", "FirstPredecessorId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChampionshipBracketNodes_StageId_FirstRegistrationId",
                table: "ChampionshipBracketNodes",
                columns: new[] { "StageId", "FirstRegistrationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChampionshipBracketNodes_StageId_RoundNumber_Position",
                table: "ChampionshipBracketNodes",
                columns: new[] { "StageId", "RoundNumber", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChampionshipBracketNodes_StageId_SecondPredecessorId",
                table: "ChampionshipBracketNodes",
                columns: new[] { "StageId", "SecondPredecessorId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChampionshipBracketNodes_StageId_SecondRegistrationId",
                table: "ChampionshipBracketNodes",
                columns: new[] { "StageId", "SecondRegistrationId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Matches_ChampionshipBracketNodes_TournamentId_ChampionshipStageId_RoundNumber_ChampionshipNodeId",
                table: "Matches",
                columns: new[] { "TournamentId", "ChampionshipStageId", "RoundNumber", "ChampionshipNodeId" },
                principalTable: "ChampionshipBracketNodes",
                principalColumns: new[] { "TournamentId", "StageId", "RoundNumber", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TournamentStages_TournamentStageParticipants_Id_ChampionRegistrationId",
                table: "TournamentStages",
                columns: new[] { "Id", "ChampionRegistrationId" },
                principalTable: "TournamentStageParticipants",
                principalColumns: new[] { "StageId", "RegistrationId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Matches_ChampionshipBracketNodes_TournamentId_ChampionshipStageId_RoundNumber_ChampionshipNodeId",
                table: "Matches");

            migrationBuilder.DropForeignKey(
                name: "FK_TournamentStages_TournamentStageParticipants_Id_ChampionRegistrationId",
                table: "TournamentStages");

            migrationBuilder.DropTable(
                name: "ChampionshipBracketNodes");

            migrationBuilder.DropTable(
                name: "ChampionshipExclusions");

            migrationBuilder.DropTable(
                name: "ChampionshipRounds");

            migrationBuilder.DropIndex(
                name: "IX_TournamentStages_Id_ChampionRegistrationId",
                table: "TournamentStages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TournamentStages_ChampionConfirmation",
                table: "TournamentStages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TournamentStages_ChampionshipDraw",
                table: "TournamentStages");

            migrationBuilder.DropIndex(
                name: "IX_TournamentStageParticipants_StageId_ChampionshipSeed",
                table: "TournamentStageParticipants");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TournamentStageParticipants_ChampionshipSeed",
                table: "TournamentStageParticipants");

            migrationBuilder.DropIndex(
                name: "IX_Matches_ChampionshipNodeId",
                table: "Matches");

            migrationBuilder.DropIndex(
                name: "IX_Matches_TournamentId_ChampionshipStageId_RoundNumber_ChampionshipNodeId",
                table: "Matches");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Matches_Championship",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ChampionConfirmedAtUtc",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "ChampionRegistrationId",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "ChampionshipDrawPreparedAtUtc",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "ChampionshipDrawVersion",
                table: "TournamentStages");

            migrationBuilder.DropColumn(
                name: "ChampionshipSeed",
                table: "TournamentStageParticipants");

            migrationBuilder.DropColumn(
                name: "ChampionshipDispute",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ChampionshipNodeId",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "ChampionshipStageId",
                table: "Matches");
        }
    }
}
