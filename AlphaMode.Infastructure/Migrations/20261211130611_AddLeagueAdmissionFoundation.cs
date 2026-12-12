using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeagueAdmissionFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LeagueNotificationOutbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecipientUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    NotificationKind = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DeliveredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueNotificationOutbox", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LeagueNotificationOutbox_AspNetUsers_RecipientUserId",
                        column: x => x.RecipientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueSeasons",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    GameId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueSeasons", x => x.Id);
                    table.CheckConstraint("CK_LeagueSeasons_State", "[State] BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_LeagueSeasons_Games_GameId",
                        column: x => x.GameId,
                        principalTable: "Games",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueTiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    AdmissionMode = table.Column<int>(type: "int", nullable: false),
                    Capacity = table.Column<int>(type: "int", nullable: false),
                    DirectPlaces = table.Column<int>(type: "int", nullable: false),
                    QualificationPlaces = table.Column<int>(type: "int", nullable: false),
                    InitialInvitationHours = table.Column<int>(type: "int", nullable: false),
                    ReplacementInvitationHours = table.Column<int>(type: "int", nullable: false),
                    ReplacementCutoffHours = table.Column<int>(type: "int", nullable: false),
                    ScheduledRosterLockAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RosterLockedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RosterRevision = table.Column<int>(type: "int", nullable: false),
                    ReconciledRosterRevision = table.Column<int>(type: "int", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueTiers", x => x.Id);
                    table.UniqueConstraint("AK_LeagueTiers_LeagueSeasonId_Id", x => new { x.LeagueSeasonId, x.Id });
                    table.CheckConstraint("CK_LeagueTiers_InvitationHours", "[InitialInvitationHours] > 0 AND [ReplacementInvitationHours] > 0 AND [ReplacementCutoffHours] >= 0");
                    table.CheckConstraint("CK_LeagueTiers_Limits", "[Ordinal] > 0 AND [Capacity] > 0 AND [DirectPlaces] >= 0 AND [QualificationPlaces] >= 0 AND CAST([DirectPlaces] AS bigint) + [QualificationPlaces] <= [Capacity]");
                    table.CheckConstraint("CK_LeagueTiers_Mode", "[AdmissionMode] BETWEEN 0 AND 3");
                    table.CheckConstraint("CK_LeagueTiers_RosterRevision", "[RosterRevision] >= 0 AND ([ReconciledRosterRevision] IS NULL OR [ReconciledRosterRevision] BETWEEN 0 AND [RosterRevision])");
                    table.ForeignKey(
                        name: "FK_LeagueTiers_LeagueSeasons_LeagueSeasonId",
                        column: x => x.LeagueSeasonId,
                        principalTable: "LeagueSeasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueTiers_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueTransferRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    IsSwap = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueTransferRequests", x => x.Id);
                    table.UniqueConstraint("AK_LeagueTransferRequests_LeagueSeasonId_Id", x => new { x.LeagueSeasonId, x.Id });
                    table.CheckConstraint("CK_LeagueTransferRequests_Dates", "[ResolvedAtUtc] IS NULL OR [ResolvedAtUtc] >= [CreatedAtUtc]");
                    table.CheckConstraint("CK_LeagueTransferRequests_Reason", "LEN(LTRIM(RTRIM([Reason]))) > 0");
                    table.CheckConstraint("CK_LeagueTransferRequests_State", "[State] BETWEEN 0 AND 3 AND (([State] = 0 AND [ResolvedAtUtc] IS NULL) OR ([State] <> 0 AND [ResolvedAtUtc] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_LeagueTransferRequests_LeagueSeasons_LeagueSeasonId",
                        column: x => x.LeagueSeasonId,
                        principalTable: "LeagueSeasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueMemberships",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TournamentRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AdmissionSource = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    EffectiveFromUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueMemberships", x => x.Id);
                    table.UniqueConstraint("AK_LeagueMemberships_LeagueSeasonId_PlayerId_Id", x => new { x.LeagueSeasonId, x.PlayerId, x.Id });
                    table.CheckConstraint("CK_LeagueMemberships_Dates", "[EndedAtUtc] IS NULL OR [EndedAtUtc] >= [EffectiveFromUtc]");
                    table.CheckConstraint("CK_LeagueMemberships_State", "[State] BETWEEN 0 AND 2 AND (([State] = 2 AND [EndedAtUtc] IS NOT NULL) OR ([State] <> 2 AND [EndedAtUtc] IS NULL)) AND ([State] <> 1 OR [TournamentRegistrationId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_LeagueMemberships_LeagueTiers_LeagueSeasonId_LeagueTierId",
                        columns: x => new { x.LeagueSeasonId, x.LeagueTierId },
                        principalTable: "LeagueTiers",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueMemberships_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueMemberships_TournamentRegistrations_TournamentRegistrationId",
                        column: x => x.TournamentRegistrationId,
                        principalTable: "TournamentRegistrations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueUnderfilledApprovals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RosterRevision = table.Column<int>(type: "int", nullable: false),
                    EntrantCount = table.Column<int>(type: "int", nullable: false),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ApprovedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueUnderfilledApprovals", x => x.Id);
                    table.CheckConstraint("CK_LeagueUnderfilledApprovals_Reason", "LEN(LTRIM(RTRIM([Reason]))) > 0");
                    table.CheckConstraint("CK_LeagueUnderfilledApprovals_Revision", "[RosterRevision] >= 0 AND [EntrantCount] >= 0");
                    table.ForeignKey(
                        name: "FK_LeagueUnderfilledApprovals_LeagueTiers_LeagueTierId",
                        column: x => x.LeagueTierId,
                        principalTable: "LeagueTiers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualificationRules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceTournamentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstRank = table.Column<int>(type: "int", nullable: false),
                    LastRank = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualificationRules", x => x.Id);
                    table.CheckConstraint("CK_QualificationRules_Ranks", "[FirstRank] > 0 AND [LastRank] >= [FirstRank] AND [Revision] > 0");
                    table.ForeignKey(
                        name: "FK_QualificationRules_LeagueTiers_LeagueSeasonId_LeagueTierId",
                        columns: x => new { x.LeagueSeasonId, x.LeagueTierId },
                        principalTable: "LeagueTiers",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualificationRules_Tournaments_SourceTournamentId",
                        column: x => x.SourceTournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueTransferLegs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTransferRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DestinationTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsOpen = table.Column<bool>(type: "bit", nullable: false),
                    ConfirmationSatisfiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PaymentSatisfiedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    EligibilityValidatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueTransferLegs", x => x.Id);
                    table.UniqueConstraint("AK_LeagueTransferLegs_LeagueSeasonId_PlayerId_DestinationTierId_Id", x => new { x.LeagueSeasonId, x.PlayerId, x.DestinationTierId, x.Id });
                    table.CheckConstraint("CK_LeagueTransferLegs_Tiers", "[SourceTierId] <> [DestinationTierId]");
                    table.ForeignKey(
                        name: "FK_LeagueTransferLegs_LeagueMemberships_LeagueSeasonId_PlayerId_SourceMembershipId",
                        columns: x => new { x.LeagueSeasonId, x.PlayerId, x.SourceMembershipId },
                        principalTable: "LeagueMemberships",
                        principalColumns: new[] { "LeagueSeasonId", "PlayerId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueTransferLegs_LeagueTiers_LeagueSeasonId_DestinationTierId",
                        columns: x => new { x.LeagueSeasonId, x.DestinationTierId },
                        principalTable: "LeagueTiers",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueTransferLegs_LeagueTiers_LeagueSeasonId_SourceTierId",
                        columns: x => new { x.LeagueSeasonId, x.SourceTierId },
                        principalTable: "LeagueTiers",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueTransferLegs_LeagueTransferRequests_LeagueSeasonId_LeagueTransferRequestId",
                        columns: x => new { x.LeagueSeasonId, x.LeagueTransferRequestId },
                        principalTable: "LeagueTransferRequests",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueQualificationRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QualificationRuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SourceFinalizedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CapturedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationRuns", x => x.Id);
                    table.CheckConstraint("CK_LeagueQualificationRuns_Dates", "[CapturedAtUtc] >= [SourceFinalizedAtUtc]");
                    table.ForeignKey(
                        name: "FK_LeagueQualificationRuns_QualificationRules_QualificationRuleId",
                        column: x => x.QualificationRuleId,
                        principalTable: "QualificationRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MembershipTransferHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTransferLegId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdministratorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipTransferHistory", x => x.Id);
                    table.CheckConstraint("CK_MembershipTransferHistory_Reason", "LEN(LTRIM(RTRIM([Reason]))) > 0");
                    table.ForeignKey(
                        name: "FK_MembershipTransferHistory_LeagueTransferLegs_LeagueTransferLegId",
                        column: x => x.LeagueTransferLegId,
                        principalTable: "LeagueTransferLegs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueQualificationCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueQualificationRunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Rank = table.Column<int>(type: "int", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueQualificationCandidates", x => x.Id);
                    table.CheckConstraint("CK_LeagueQualificationCandidates_Rank", "[Rank] > 0 AND [Sequence] > 0");
                    table.ForeignKey(
                        name: "FK_LeagueQualificationCandidates_LeagueQualificationRuns_LeagueQualificationRunId",
                        column: x => x.LeagueQualificationRunId,
                        principalTable: "LeagueQualificationRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueQualificationCandidates_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LeagueSeatReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeasonId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueTierId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlayerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QualificationCandidateId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TransferLegId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AdmissionSource = table.Column<int>(type: "int", nullable: false),
                    ReservedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReleasedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeagueSeatReservations", x => x.Id);
                    table.CheckConstraint("CK_LeagueSeatReservations_Dates", "[ExpiresAtUtc] > [ReservedAtUtc] AND ([ReleasedAtUtc] IS NULL OR [ReleasedAtUtc] >= [ReservedAtUtc])");
                    table.CheckConstraint("CK_LeagueSeatReservations_QualificationSource", "([QualificationCandidateId] IS NOT NULL AND [AdmissionSource] = 1) OR ([QualificationCandidateId] IS NULL AND [AdmissionSource] <> 1)");
                    table.CheckConstraint("CK_LeagueSeatReservations_Source", "([TransferLegId] IS NOT NULL AND [AdmissionSource] = 3) OR ([TransferLegId] IS NULL AND [AdmissionSource] BETWEEN 0 AND 2)");
                    table.ForeignKey(
                        name: "FK_LeagueSeatReservations_LeagueQualificationCandidates_QualificationCandidateId",
                        column: x => x.QualificationCandidateId,
                        principalTable: "LeagueQualificationCandidates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueSeatReservations_LeagueTiers_LeagueSeasonId_LeagueTierId",
                        columns: x => new { x.LeagueSeasonId, x.LeagueTierId },
                        principalTable: "LeagueTiers",
                        principalColumns: new[] { "LeagueSeasonId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueSeatReservations_LeagueTransferLegs_LeagueSeasonId_PlayerId_LeagueTierId_TransferLegId",
                        columns: x => new { x.LeagueSeasonId, x.PlayerId, x.LeagueTierId, x.TransferLegId },
                        principalTable: "LeagueTransferLegs",
                        principalColumns: new[] { "LeagueSeasonId", "PlayerId", "DestinationTierId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LeagueSeatReservations_Players_PlayerId",
                        column: x => x.PlayerId,
                        principalTable: "Players",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TournamentInvitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeagueSeatReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    IsReplacement = table.Column<bool>(type: "bit", nullable: false),
                    IssuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DeadlineAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RespondedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentInvitations", x => x.Id);
                    table.CheckConstraint("CK_TournamentInvitations_Dates", "[DeadlineAtUtc] > [IssuedAtUtc] AND ([RespondedAtUtc] IS NULL OR [RespondedAtUtc] >= [IssuedAtUtc])");
                    table.CheckConstraint("CK_TournamentInvitations_State", "[State] BETWEEN 0 AND 4 AND (([State] = 0 AND [RespondedAtUtc] IS NULL) OR ([State] <> 0 AND [RespondedAtUtc] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_TournamentInvitations_LeagueSeatReservations_LeagueSeatReservationId",
                        column: x => x.LeagueSeatReservationId,
                        principalTable: "LeagueSeatReservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueMemberships_LeagueSeasonId_LeagueTierId",
                table: "LeagueMemberships",
                columns: new[] { "LeagueSeasonId", "LeagueTierId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueMemberships_LeagueSeasonId_PlayerId",
                table: "LeagueMemberships",
                columns: new[] { "LeagueSeasonId", "PlayerId" },
                unique: true,
                filter: "[State] IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueMemberships_LeagueTierId_State",
                table: "LeagueMemberships",
                columns: new[] { "LeagueTierId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueMemberships_PlayerId",
                table: "LeagueMemberships",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueMemberships_TournamentRegistrationId",
                table: "LeagueMemberships",
                column: "TournamentRegistrationId",
                unique: true,
                filter: "[TournamentRegistrationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueNotificationOutbox_CreatedAtUtc",
                table: "LeagueNotificationOutbox",
                column: "CreatedAtUtc",
                filter: "[DeliveredAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueNotificationOutbox_EventId_RecipientUserId_NotificationKind",
                table: "LeagueNotificationOutbox",
                columns: new[] { "EventId", "RecipientUserId", "NotificationKind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueNotificationOutbox_RecipientUserId",
                table: "LeagueNotificationOutbox",
                column: "RecipientUserId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationCandidates_LeagueQualificationRunId_PlayerId",
                table: "LeagueQualificationCandidates",
                columns: new[] { "LeagueQualificationRunId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationCandidates_LeagueQualificationRunId_Sequence",
                table: "LeagueQualificationCandidates",
                columns: new[] { "LeagueQualificationRunId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationCandidates_PlayerId",
                table: "LeagueQualificationCandidates",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationRuns_OperationId",
                table: "LeagueQualificationRuns",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueQualificationRuns_QualificationRuleId",
                table: "LeagueQualificationRuns",
                column: "QualificationRuleId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeasons_GameId_Code",
                table: "LeagueSeasons",
                columns: new[] { "GameId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_LeagueSeasonId_LeagueTierId",
                table: "LeagueSeatReservations",
                columns: new[] { "LeagueSeasonId", "LeagueTierId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_LeagueSeasonId_PlayerId",
                table: "LeagueSeatReservations",
                columns: new[] { "LeagueSeasonId", "PlayerId" },
                unique: true,
                filter: "[ReleasedAtUtc] IS NULL AND [TransferLegId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_LeagueSeasonId_PlayerId_LeagueTierId_TransferLegId",
                table: "LeagueSeatReservations",
                columns: new[] { "LeagueSeasonId", "PlayerId", "LeagueTierId", "TransferLegId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_LeagueTierId_ReleasedAtUtc_ExpiresAtUtc",
                table: "LeagueSeatReservations",
                columns: new[] { "LeagueTierId", "ReleasedAtUtc", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_PlayerId",
                table: "LeagueSeatReservations",
                column: "PlayerId");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_QualificationCandidateId",
                table: "LeagueSeatReservations",
                column: "QualificationCandidateId",
                unique: true,
                filter: "[ReleasedAtUtc] IS NULL AND [QualificationCandidateId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueSeatReservations_TransferLegId",
                table: "LeagueSeatReservations",
                column: "TransferLegId",
                unique: true,
                filter: "[ReleasedAtUtc] IS NULL AND [TransferLegId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTiers_LeagueSeasonId_Ordinal",
                table: "LeagueTiers",
                columns: new[] { "LeagueSeasonId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTiers_TournamentId",
                table: "LeagueTiers",
                column: "TournamentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_LeagueSeasonId_DestinationTierId",
                table: "LeagueTransferLegs",
                columns: new[] { "LeagueSeasonId", "DestinationTierId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_LeagueSeasonId_LeagueTransferRequestId",
                table: "LeagueTransferLegs",
                columns: new[] { "LeagueSeasonId", "LeagueTransferRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_LeagueSeasonId_PlayerId_SourceMembershipId",
                table: "LeagueTransferLegs",
                columns: new[] { "LeagueSeasonId", "PlayerId", "SourceMembershipId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_LeagueSeasonId_SourceTierId",
                table: "LeagueTransferLegs",
                columns: new[] { "LeagueSeasonId", "SourceTierId" });

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_LeagueTransferRequestId_PlayerId",
                table: "LeagueTransferLegs",
                columns: new[] { "LeagueTransferRequestId", "PlayerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferLegs_SourceMembershipId",
                table: "LeagueTransferLegs",
                column: "SourceMembershipId",
                unique: true,
                filter: "[IsOpen] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_LeagueTransferRequests_OperationId",
                table: "LeagueTransferRequests",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeagueUnderfilledApprovals_LeagueTierId_RosterRevision",
                table: "LeagueUnderfilledApprovals",
                columns: new[] { "LeagueTierId", "RosterRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MembershipTransferHistory_LeagueTransferLegId",
                table: "MembershipTransferHistory",
                column: "LeagueTransferLegId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualificationRules_LeagueSeasonId_LeagueTierId",
                table: "QualificationRules",
                columns: new[] { "LeagueSeasonId", "LeagueTierId" });

            migrationBuilder.CreateIndex(
                name: "IX_QualificationRules_LeagueTierId_Revision",
                table: "QualificationRules",
                columns: new[] { "LeagueTierId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualificationRules_SourceTournamentId",
                table: "QualificationRules",
                column: "SourceTournamentId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentInvitations_LeagueSeatReservationId",
                table: "TournamentInvitations",
                column: "LeagueSeatReservationId",
                unique: true,
                filter: "[State] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentInvitations_OperationId",
                table: "TournamentInvitations",
                column: "OperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentInvitations_State_DeadlineAtUtc",
                table: "TournamentInvitations",
                columns: new[] { "State", "DeadlineAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LeagueNotificationOutbox");

            migrationBuilder.DropTable(
                name: "LeagueUnderfilledApprovals");

            migrationBuilder.DropTable(
                name: "MembershipTransferHistory");

            migrationBuilder.DropTable(
                name: "TournamentInvitations");

            migrationBuilder.DropTable(
                name: "LeagueSeatReservations");

            migrationBuilder.DropTable(
                name: "LeagueQualificationCandidates");

            migrationBuilder.DropTable(
                name: "LeagueTransferLegs");

            migrationBuilder.DropTable(
                name: "LeagueQualificationRuns");

            migrationBuilder.DropTable(
                name: "LeagueMemberships");

            migrationBuilder.DropTable(
                name: "LeagueTransferRequests");

            migrationBuilder.DropTable(
                name: "QualificationRules");

            migrationBuilder.DropTable(
                name: "LeagueTiers");

            migrationBuilder.DropTable(
                name: "LeagueSeasons");
        }
    }
}
