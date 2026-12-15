using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatingEntityVerificationAndPlayoffScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_LeagueQualificationRunId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes");

            migrationBuilder.AddColumn<Guid>(
                name: "ReplacesReservationId",
                table: "TournamentInvitations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualifiedAtRank",
                table: "LeagueQualificationPlayoffEntrants",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FirstAwardRank",
                table: "LeagueQualificationDisputes",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentRoundId",
                table: "LeagueQualificationDisputes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VacancyReservationId",
                table: "LeagueQualificationDisputes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LeagueQualificationDisputePlayers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisputeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationDisputePlayers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationDisputePlayers_LeagueQualificationDisputes_DisputeId",
                        column: x => x.DisputeId,
                        principalTable: "LeagueQualificationDisputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationDisputePlayers_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentOperatingEntities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LegalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RegistryCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentOperatingEntities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReceivingAccountOwnershipVerifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReceivingBankAccountRevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperatingEntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VerifiedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Method = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    EvidenceReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    VerifiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RevokedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedByAdminId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    RevocationReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceivingAccountOwnershipVerifications", x => x.Id);
                    table.CheckConstraint("CK_ReceivingAccountOwnershipVerifications_Evidence", "LEN([VerifiedByAdminId]) > 0 AND LEN([Method]) > 0 AND LEN([EvidenceReference]) > 0");
                    table.CheckConstraint("CK_ReceivingAccountOwnershipVerifications_Revocation", "([RevokedAtUtc] IS NULL AND [RevokedByAdminId] IS NULL AND [RevocationReason] IS NULL) OR ([RevokedAtUtc] IS NOT NULL AND [RevokedAtUtc] >= [VerifiedAtUtc] AND [RevokedByAdminId] IS NOT NULL AND LEN([RevokedByAdminId]) > 0 AND [RevocationReason] IS NOT NULL AND LEN([RevocationReason]) > 0)");
                    table.ForeignKey(
                        name: "FK_ReceivingAccountOwnershipVerifications_PaymentOperatingEntities_OperatingEntityId",
                        column: x => x.OperatingEntityId,
                        principalTable: "PaymentOperatingEntities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReceivingAccountOwnershipVerifications_ReceivingBankAccountRevisions_ReceivingBankAccountRevisionId",
                        column: x => x.ReceivingBankAccountRevisionId,
                        principalTable: "ReceivingBankAccountRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentInvitations_ReplacesReservationId",
                table: "TournamentInvitations",
                column: "ReplacesReservationId",
                unique: true,
                filter: "[ReplacesReservationId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LeagueQualificationPlayoffEntrants_SharedRank",
                table: "LeagueQualificationPlayoffEntrants",
                sql: "[QualifiedAtRank] IS NULL OR ([QualifiedAtRank] > 0 AND [PlayoffRank] IS NOT NULL AND [AwardedQualificationRank] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_LeagueQualificationRunId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes",
                columns: new[] { "LeagueQualificationRunId", "FirstAffectedRank", "LastAffectedRank" },
                unique: true,
                filter: "[ParentRoundId] IS NULL AND [VacancyReservationId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_ParentRoundId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes",
                columns: new[] { "ParentRoundId", "FirstAffectedRank", "LastAffectedRank" },
                unique: true,
                filter: "[ParentRoundId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes",
                column: "VacancyReservationId",
                unique: true,
                filter: "[VacancyReservationId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LeagueQualificationDisputes_Scope",
                table: "LeagueQualificationDisputes",
                sql: "([ParentRoundId] IS NULL OR [VacancyReservationId] IS NULL) AND ([FirstAwardRank] IS NULL OR ([FirstAwardRank] > 0 AND ([ParentRoundId] IS NOT NULL OR ([FirstAwardRank] >= [FirstAffectedRank] AND CAST([FirstAwardRank] AS bigint) + [PlacesAvailable] - 1 <= [LastAffectedRank]))))");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputePlayers_DisputeId_PlayerId",
                table: "LeagueQualificationDisputePlayers",
                columns: new[] { "DisputeId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputePlayers_PlayerId",
                table: "LeagueQualificationDisputePlayers",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentOperatingEntities_RegistryCode",
                table: "PaymentOperatingEntities",
                column: "RegistryCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingAccountOwnershipVerifications_OperatingEntityId",
                table: "ReceivingAccountOwnershipVerifications",
                column: "OperatingEntityId");

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingAccountOwnershipVerifications_ReceivingBankAccountRevisionId",
                table: "ReceivingAccountOwnershipVerifications",
                column: "ReceivingBankAccountRevisionId",
                unique: true,
                filter: "[RevokedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingAccountOwnershipVerifications_ReceivingBankAccountRevisionId_VerifiedAtUtc",
                table: "ReceivingAccountOwnershipVerifications",
                columns: new[] { "ReceivingBankAccountRevisionId", "VerifiedAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_LeagueQualificationDisputes_LeagueQualificationPlayoffRounds_ParentRoundId",
                table: "LeagueQualificationDisputes",
                column: "ParentRoundId",
                principalTable: "LeagueQualificationPlayoffRounds",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LeagueQualificationDisputes_LeagueSeatReservations_VacancyReservationId",
                table: "LeagueQualificationDisputes",
                column: "VacancyReservationId",
                principalTable: "LeagueSeatReservations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TournamentInvitations_LeagueSeatReservations_ReplacesReservationId",
                table: "TournamentInvitations",
                column: "ReplacesReservationId",
                principalTable: "LeagueSeatReservations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_LeagueQualificationDisputes_LeagueQualificationPlayoffRounds_ParentRoundId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropForeignKey(
                name: "FK_LeagueQualificationDisputes_LeagueSeatReservations_VacancyReservationId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropForeignKey(
                name: "FK_TournamentInvitations_LeagueSeatReservations_ReplacesReservationId",
                table: "TournamentInvitations");

            migrationBuilder.DropTable(
                name: "LeagueQualificationDisputePlayers");

            migrationBuilder.DropTable(
                name: "ReceivingAccountOwnershipVerifications");

            migrationBuilder.DropTable(
                name: "PaymentOperatingEntities");

            migrationBuilder.DropIndex(
                name: "IX_TournamentInvitations_ReplacesReservationId",
                table: "TournamentInvitations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LeagueQualificationPlayoffEntrants_SharedRank",
                table: "LeagueQualificationPlayoffEntrants");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_LeagueQualificationRunId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_ParentRoundId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropIndex(
                name: "IX_LeagueQualificationDisputes_VacancyReservationId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LeagueQualificationDisputes_Scope",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropColumn(
                name: "ReplacesReservationId",
                table: "TournamentInvitations");

            migrationBuilder.DropColumn(
                name: "QualifiedAtRank",
                table: "LeagueQualificationPlayoffEntrants");

            migrationBuilder.DropColumn(
                name: "FirstAwardRank",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropColumn(
                name: "ParentRoundId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.DropColumn(
                name: "VacancyReservationId",
                table: "LeagueQualificationDisputes");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationDisputes_LeagueQualificationRunId_FirstAffectedRank_LastAffectedRank",
                table: "LeagueQualificationDisputes",
                columns: new[] { "LeagueQualificationRunId", "FirstAffectedRank", "LastAffectedRank" },
                unique: true);
        }
    }
}
