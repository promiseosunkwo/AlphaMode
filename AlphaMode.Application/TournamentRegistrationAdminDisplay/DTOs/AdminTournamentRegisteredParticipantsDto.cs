namespace AlphaMode.Application.TournamentRegistrationAdminDisplay.DTOs;

public class AdminTournamentRegisteredParticipantsDto
{
    public AdminTournamentReadinessDto Tournament { get; set; } = new();

    public AlphaMode.Application.Common.Models.PagedResult<AdminTournamentRegisteredParticipantDto> ParticipantPage { get; set; } = new();
}
