using Microsoft.EntityFrameworkCore;
using QualityAssurance.Api.Services;

namespace QualityAssurance.Tests;

public sealed partial class QualityShipmentCommentServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dismissed_mentions_never_deliver_even_if_the_read_marker_is_missing(bool missingReadMarker)
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync();
        await fixture.Service.PostAsync(shipment.Id, new("Review this @two"), fixture.Admin);
        var recipient = fixture.Access(2, "TEST\\two", "Person Two", canEdit: false, teamAccess: true);
        await fixture.Service.DismissAllNotificationsAsync(recipient);
        if (missingReadMarker)
            await fixture.Db.MentionNotifications.ExecuteUpdateAsync(update => update
                .SetProperty(notification => notification.ReadAt, (DateTimeOffset?)null));

        var push = new RecordingPushPublisher(_ => true);
        await using var services = fixture.CreateDeliveryServices(push);
        using var signal = new QualityMentionDeliverySignal();
        using var worker = CreateWorker(services, signal);

        Assert.Equal(0, await worker.PublishPendingAsync());
        Assert.Empty(push.Notifications);
        Assert.Empty(await fixture.Service.NotificationsAsync(false, recipient));
        Assert.Null((await fixture.Db.MentionNotifications.AsNoTracking().SingleAsync()).PortalPushPublishedAt);
    }
}
