using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SonAero.Platform.Notifications;

namespace QualityAssurance.Api.Services;

public sealed class PortalPushOptions
{
    public const string SectionName = "PortalPush";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = string.Empty;
    public string ProducerKey { get; set; } = string.Empty;

    internal bool CanPublish(IHostEnvironment environment) =>
        Enabled && !string.IsNullOrWhiteSpace(ProducerKey)
        && Uri.TryCreate(BaseUrl, UriKind.Absolute, out var portal)
        && string.IsNullOrEmpty(portal.UserInfo)
        && (portal.Scheme == Uri.UriSchemeHttps || (environment.IsDevelopment() && portal.Scheme == Uri.UriSchemeHttp));
}

public interface IArdaPushNotificationPublisher
{
    Task<bool> PublishAsync(
        ArdaPushNotificationRequest notification,
        CancellationToken cancellationToken = default);
}

public sealed class PortalPushNotificationPublisher(
    HttpClient httpClient,
    IOptions<PortalPushOptions> options,
    ILogger<PortalPushNotificationPublisher> logger,
    IHostEnvironment environment) : IArdaPushNotificationPublisher
{
    private const string SourceModule = "quality-assurance";

    public async Task<bool> PublishAsync(
        ArdaPushNotificationRequest notification,
        CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (!settings.Enabled) return false;

        if (!settings.CanPublish(environment)) return false;
        var portalBaseUrl = new Uri(settings.BaseUrl, UriKind.Absolute);

        try
        {
            var endpoint = new Uri(
                portalBaseUrl,
                $"/api/push/producers/{SourceModule}/notifications");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(notification)
            };
            request.Headers.TryAddWithoutValidation("X-Arda-Push-Key", settings.ProducerKey);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.Accepted)
            {
                logger.LogWarning(
                    "Portal Web Push rejected Quality notification {NotificationKey} with HTTP {StatusCode}.",
                    notification.SourceNotificationKey,
                    (int)response.StatusCode);
                return false;
            }
            var receipt = await response.Content.ReadFromJsonAsync<ProducerReceipt>(cancellationToken);
            if (receipt is { NotificationId: > 0 }) return true;
            logger.LogWarning("Portal Web Push did not return a receipt for {NotificationKey}.", notification.SourceNotificationKey);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // The Quality notification is already durable in its own inbox. A
            // temporary Portal outage must not roll back or fail the comment.
            logger.LogWarning(
                exception,
                "Portal Web Push delivery could not be queued for Quality notification {NotificationKey}.",
                notification.SourceNotificationKey);
            return false;
        }
    }

    private sealed record ProducerReceipt(long NotificationId);
}

public interface IQualityMentionDeliverySignal
{
    void Wake();
}

public sealed class QualityMentionDeliverySignal : IQualityMentionDeliverySignal, IDisposable
{
    private readonly SemaphoreSlim signal = new(0, 1);

    public void Wake()
    {
        try { signal.Release(); }
        catch (SemaphoreFullException) { } // A wake-up is already pending.
    }

    public Task<bool> WaitAsync(CancellationToken cancellationToken) =>
        signal.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

    public void Dispose() => signal.Dispose();
}

public sealed class QualityPortalPushBridgeWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PortalPushOptions> options,
    TimeProvider timeProvider,
    QualityMentionDeliverySignal signal,
    ILogger<QualityPortalPushBridgeWorker> logger,
    IHostEnvironment environment) : BackgroundService
{
    private long cursor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        if (!options.Value.CanPublish(environment))
        {
            logger.LogWarning("Quality Portal Push requires a valid Portal URL and producer key. Quality Mentions remains available.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishPendingAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Pending Quality notifications could not be reconciled with Portal Web Push.");
            }
            await signal.WaitAsync(stoppingToken);
        }
    }

    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QualityAssurance.Api.Data.QualityAssuranceDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IArdaPushNotificationPublisher>();
        var comments = scope.ServiceProvider.GetRequiredService<QualityShipmentCommentService>();
        var queue = db.MentionNotifications.AsNoTracking()
            .Where(notification => notification.PortalPushPublishedAt == null
                && notification.ReadAt == null && notification.DismissedAt == null);
        var pending = await ReadBatchAsync(cursor);
        if (pending.Count == 0 && cursor != 0)
        {
            cursor = 0;
            pending = await ReadBatchAsync(cursor);
        }
        if (pending.Count == 0) return 0;

        var pendingShipmentIds = pending
            .Select(notification => notification.ShipmentId)
            .Distinct()
            .ToList();
        var shipments = await db.Shipments.AsNoTracking()
            .Where(shipment => pendingShipmentIds.Contains(shipment.Id))
            .ToDictionaryAsync(shipment => shipment.Id, cancellationToken);
        var published = 0;
        foreach (var notification in pending)
        {
            // Move past a failed row for this pass; wrap around to retry it without
            // letting it block delivery of newer mentions.
            cursor = notification.Id;
            if (!shipments.TryGetValue(notification.ShipmentId, out var shipment)
                || !await comments.CanDeliverAsync(notification, shipment, cancellationToken)
                || !await publisher.PublishAsync(Request(notification, shipment.IsShipped), cancellationToken))
                continue;
            published += await db.MentionNotifications
                .Where(candidate => candidate.Id == notification.Id && candidate.PortalPushPublishedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(
                    candidate => candidate.PortalPushPublishedAt, timeProvider.GetUtcNow()), cancellationToken);
        }
        return published;

        Task<List<QualityAssurance.Api.Models.QualityMentionNotification>> ReadBatchAsync(long afterId) =>
            queue.Where(notification => notification.Id > afterId).OrderBy(notification => notification.Id)
                .Take(20).ToListAsync(cancellationToken);
    }

    public static ArdaPushNotificationRequest Request(
        QualityAssurance.Api.Models.QualityMentionNotification notification,
        bool isShipped) => new(
            $"quality-mention-{notification.Id}",
            notification.RecipientAccountName,
            $"{(notification.ActorDisplayName.Length > 120 ? notification.ActorDisplayName[..120] : notification.ActorDisplayName)} mentioned you in Quality",
            notification.BodyPreview,
            $"/#/shipping-status?shipment={notification.ShipmentId}&comments=1&notification={notification.Id}&status={(isShipped ? "shipped" : "open")}");
}
