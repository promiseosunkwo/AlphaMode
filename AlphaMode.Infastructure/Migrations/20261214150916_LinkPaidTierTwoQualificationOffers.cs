using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlphaMode.Infastructure.Migrations
{
    /// <inheritdoc />
    public partial class LinkPaidTierTwoQualificationOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PaidSourceMembershipId",
                table: "TournamentInvitations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentInvitations_PaidSourceMembershipId",
                table: "TournamentInvitations",
                column: "PaidSourceMembershipId");

            migrationBuilder.AddForeignKey(
                name: "FK_TournamentInvitations_LeagueMemberships_PaidSourceMembershipId",
                table: "TournamentInvitations",
                column: "PaidSourceMembershipId",
                principalTable: "LeagueMemberships",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TournamentInvitations_LeagueMemberships_PaidSourceMembershipId",
                table: "TournamentInvitations");

            migrationBuilder.DropIndex(
                name: "IX_TournamentInvitations_PaidSourceMembershipId",
                table: "TournamentInvitations");

            migrationBuilder.DropColumn(
                name: "PaidSourceMembershipId",
                table: "TournamentInvitations");
        }
    }
}
