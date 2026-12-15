using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeagueQualificationPlayoffs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId",
                table: "LeagueQualificationRuns");

            migrationBuilder.AddColumn<int>(
                name: "FingerprintVersion",
                table: "LeagueQualificationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsCurrent",
                table: "LeagueQualificationRuns",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "RunRevision",
                table: "LeagueQualificationRuns",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "SourceFingerprint",
                table: "LeagueQualificationRuns",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "State",
                table: "LeagueQualificationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<byte[]>(
                name: "Version",
                table: "LeagueQualificationRuns",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateTable(
                name: "LeagueQualificationDisputes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueQualificationRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstAffectedRank = table.Column<int>(type: "int", nullable: false),
                    LastAffectedRank = table.Column<int>(type: "int", nullable: false),
                    PlacesAvailable = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationDisputes", x => x.Id);
                    table.CheckConstraint("CK_LeagueQualificationDisputes_Dates", "[ResolvedAtUtc] IS NULL OR [ResolvedAtUtc] >= [CreatedAtUtc]");
                    table.CheckConstraint("CK_LeagueQualificationDisputes_Positions", "[FirstAffectedRank] > 0 AND [LastAffectedRank] > [FirstAffectedRank] AND [PlacesAvailable] > 0 AND [PlacesAvailable] <= CAST([LastAffectedRank] AS bigint) - [FirstAffectedRank]");
                    table.ForeignKey(
                        name: "FK_LeagueQualificationDisputes_LeagueQualificationRuns_LeagueQualificationRunId",
                        column: x => x.LeagueQualificationRunId,
                        principalTable: "LeagueQualificationRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueQualificationPlayoffRounds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisputeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Format = table.Column<int>(type: "int", nullable: false),
                    FirstAwardRank = table.Column<int>(type: "int", nullable: false),
                    PlacesAvailable = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinalizedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResultFingerprint = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationPlayoffRounds", x => x.Id);
                    table.CheckConstraint("CK_LeagueQualificationPlayoffRounds_Finalized", "([FinalizedAtUtc] IS NULL AND [ResultFingerprint] IS NULL) OR ([FinalizedAtUtc] IS NOT NULL AND [FinalizedAtUtc] >= [CreatedAtUtc] AND [ResultFingerprint] IS NOT NULL AND LEN([ResultFingerprint]) = 64)");
                    table.CheckConstraint("CK_LeagueQualificationPlayoffRounds_Format", "[Sequence] > 0 AND [FirstAwardRank] > 0 AND [PlacesAvailable] > 0 AND ([Format] = 3 OR ([Format] = 1 AND [PlacesAvailable] = 1))");
                    table.ForeignKey(
                        name: "FK_LeagueQualificationPlayoffRounds_LeagueQualificationDisputes_DisputeId",
                        column: x => x.DisputeId,
                        principalTable: "LeagueQualificationDisputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationPlayoffRounds_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueQualificationPlayoffEntrants",
                columns: table => new
                {
                    PlayoffRoundId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayoffRank = table.Column<int>(type: "int", nullable: true),
                    AwardedQualificationRank = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationPlayoffEntrants", x => new { x.PlayoffRoundId, x.PlayerId });
                    table.CheckConstraint("CK_LeagueQualificationPlayoffEntrants_Ranks", "([PlayoffRank] IS NULL OR [PlayoffRank] > 0) AND ([AwardedQualificationRank] IS NULL OR ([AwardedQualificationRank] > 0 AND [PlayoffRank] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_LeagueQualificationPlayoffEntrants_LeagueQualificationPlayoffRounds_PlayoffRoundId",
                        column: x => x.PlayoffRoundId,
                        principalTable: "LeagueQualificationPlayoffRounds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationPlayoffEntrants_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId",
                table: "LeagueQualificationRuns",
                column: "QualificationRuleId",
                unique: true,
                filter: "[IsCurrent] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId_RunRevision",
                table: "LeagueQualificationRuns",
                columns: new[] { "QualificationRuleId", "RunRevision" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_LeagueQualificationRuns_Fingerprint",
                table: "LeagueQualificationRuns",
                sql: "([State] <> 1 AND [FingerprintVersion] = 0 AND [SourceFingerprint] IS NULL) OR ([FingerprintVersion] > 0 AND [SourceFingerprint] IS NOT NULL AND LEN([SourceFingerprint]) = 64)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LeagueQualificationRuns_Revision",
                table: "LeagueQualificationRuns",
                sql: "[RunRevision] > 0 AND (([IsCurrent] = 1 AND [State] IN (0, 1)) OR ([IsCurrent] = 0 AND [State] = 2))");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_LeagueQualificationRunId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes",
                columns: new[] { "LeagueQualificationRunId", "FirstAffectedRank", "LastAffectedRank" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffEntrants_PlayerId",
                table: "LeagueQualificationPlayoffEntrants",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffEntrants_PlayoffRoundId_AwardedQualificationRank",
                table: "LeagueQualificationPlayoffEntrants",
                columns: new[] { "PlayoffRoundId", "AwardedQualificationRank" },
                unique: true,
                filter: "[AwardedQualificationRank] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffRounds_DisputeId",
                table: "LeagueQualificationPlayoffRounds",
                column: "DisputeId",
                unique: true,
                filter: "[FinalizedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffRounds_DisputeId_Sequence",
                table: "LeagueQualificationPlayoffRounds",
                columns: new[] { "DisputeId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffRounds_OperationId",
                table: "LeagueQualificationPlayoffRounds",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationPlayoffRounds_TournamentId",
                table: "LeagueQualificationPlayoffRounds",
                column: "TournamentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LeagueQualificationPlayoffEntrants");

            migrationBuilder.DropTable(
                name: "LeagueQualificationPlayoffRounds");

            migrationBuilder.DropTable(
                name: "LeagueQualificationDisputes");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId_RunRevision",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LeagueQualificationRuns_Fingerprint",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LeagueQualificationRuns_Revision",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "FingerprintVersion",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "IsCurrent",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "RunRevision",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "SourceFingerprint",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "State",
                table: "LeagueQualificationRuns");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "LeagueQualificationRuns");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId",
                table: "LeagueQualificationRuns",
                column: "QualificationRuleId",
                unique: true);
        }
    }
}
