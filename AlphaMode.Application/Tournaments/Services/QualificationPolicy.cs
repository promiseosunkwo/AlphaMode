using AlphaMode.Application.Common.Models;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;

namespace AlphaMode.Application.Tournaments.Services;

public static class QualificationPolicy
{
    public static Result ValidateConfiguration(TournamentFormat format, int finalists, DateTime? registrationOpens,
        DateTime? registrationCloses, DateTime? checkInOpens, DateTime? checkInCloses, DateTime starts)
    {
        if (format != TournamentFormat.SingleElimination)
            return Result.Failure("The championship must use single elimination.");
        if (finalists < 2)
            return Result.Failure("The championship requires at least two finalists.");
        if (registrationOpens is not DateTime opens || registrationCloses is not DateTime closes ||
            checkInOpens is not DateTime first || checkInCloses is not DateTime last ||
            opens.Kind == DateTimeKind.Local || closes.Kind == DateTimeKind.Local ||
            first.Kind == DateTimeKind.Local || last.Kind == DateTimeKind.Local || starts.Kind == DateTimeKind.Local ||
            opens >= closes || closes > first || first >= last || last > starts)
            return Result.Failure("Enter UTC registration and check-in windows. Registration must close before check-in, and check-in must close by tournament start.");

        return Result.Success();
    }

    public static Result CheckIn(Tournament tournament, TournamentRegistrationStatus status, bool playerActive,
        bool enabled, DateTime utcNow)
    {
        if (!enabled) return Result.Failure("Tournament qualification is unavailable.");
        if (!playerActive) return Result.Failure("Inactive players cannot check in.");
        if (tournament.Status is not (TournamentStatus.Upcoming or TournamentStatus.RegistrationOpen))
            return Result.Failure("Check-in is unavailable for this tournament.");
        if (status == TournamentRegistrationStatus.CheckedIn) return Result.Success("You are already checked in.");
        if (status == TournamentRegistrationStatus.PendingPayment)
            return Result.Failure("Payment must be completed before check-in.");
        if (status != TournamentRegistrationStatus.Registered)
            return Result.Failure("This registration is not eligible for check-in.");
        if (tournament.CheckInOpensUtc is not DateTime opens || tournament.CheckInClosesUtc is not DateTime closes)
            return Result.Failure("The check-in window has not been configured.");
        if (utcNow < opens) return Result.Failure("Check-in has not opened.");
        if (utcNow >= closes) return Result.Failure("Check-in has closed.");
        return Result.Success();
    }
}
