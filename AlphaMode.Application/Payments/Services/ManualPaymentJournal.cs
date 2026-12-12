using System.Text.Json;
using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Entities;

namespace AlphaMode.Application.Payments.Services;

internal static class ManualPaymentJournal
{
    internal static void Stage(IApplicationDbContext db, string action, string entity, Guid entityId, string? actor,
        object details, string recipient, string title, string message, DateTimeOffset now)
    {
        var audit = new AuditLog { Action = action, EntityName = entity, EntityId = entityId.ToString(),
            UserId = actor, Changes = JsonSerializer.Serialize(details) };
        db.AuditLogs.Add(audit);
        db.Notifications.Add(new Notification { UserId = recipient, Title = title, Message = message });
        db.LeagueNotificationOutbox.Add(new LeagueNotificationOutbox
        {
            EventId = audit.Id, RecipientUserId = recipient, NotificationKind = action,
            Title = title, Message = message, CreatedAtUtc = now, DeliveredAtUtc = now
        });
    }
}
