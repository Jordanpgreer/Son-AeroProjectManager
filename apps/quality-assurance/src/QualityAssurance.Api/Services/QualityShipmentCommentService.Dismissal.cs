using Microsoft.EntityFrameworkCore;
using QualityAssurance.Api.Auth;
using QualityAssurance.Api.Models;
using SonAero.Platform.Security;

namespace QualityAssurance.Api.Services;

public sealed partial class QualityShipmentCommentService
{
    public async Task<bool> DismissNotificationAsync(
        long notificationId,
        QualityAssuranceAccessProfile access,
        CancellationToken cancellationToken = default)
    {
        var visible = (await DismissibleNotificationsAsync(access, cancellationToken))
            .Where(notification => notification.Id == notificationId);
        var now = DateTimeOffset.UtcNow;
        var changed = await visible.Where(notification => notification.DismissedAt == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(notification => notification.ReadAt, notification => notification.ReadAt ?? now)
                .SetProperty(notification => notification.DismissedAt, now), cancellationToken);
        // Repeated dismissals succeed only while the same recipient still has record access.
        return changed > 0 || await visible.AnyAsync(cancellationToken);
    }

    public async Task DismissAllNotificationsAsync(
        QualityAssuranceAccessProfile access,
        CancellationToken cancellationToken = default)
    {
        var visible = await DismissibleNotificationsAsync(access, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await visible.Where(notification => notification.DismissedAt == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(notification => notification.ReadAt, notification => notification.ReadAt ?? now)
                .SetProperty(notification => notification.DismissedAt, now), cancellationToken);
    }

    private async Task<IQueryable<QualityMentionNotification>> DismissibleNotificationsAsync(
        QualityAssuranceAccessProfile access, CancellationToken cancellationToken)
    {
        EnsurePermission(access, QualityAssurancePermissions.ShipmentsView, "view the shipping queue");
        EnsurePermission(access, QualityAssurancePermissions.CommentsView, "view shipment comments");
        return VisibleNotifications(db.MentionNotifications, access,
                await teams.GetContextAsync(access.UserId, cancellationToken))
            .Where(notification => notification.RecipientUserId == access.UserId);
    }
}
