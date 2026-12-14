using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.FileProviders;
using QualityAssurance.Api.Auth;
using QualityAssurance.Api.Data;
using QualityAssurance.Api.Dtos;
using QualityAssurance.Api.Models;
using QualityAssurance.Api.Services;
using SonAero.Platform.Notifications;
using SonAero.Platform.Security;

namespace QualityAssurance.Tests;

public sealed partial class QualityShipmentCommentServiceTests
{
    [Fact]
    public async Task Migration_backfills_the_previous_comments_field_into_the_thread()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(new DbContextOptionsBuilder<QualityAssuranceDbContext>()
            .UseSqlite(connection)
            .Options);
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20260813190849_AddQualityShippingLayoutPreferences");
        var legacyBody = new string('x', 2500);
        var createdAt = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO QualityShipments
                (Status, SalesOrderNumber, PartNumber, Customer, TaskType, Comments,
                 IsShipped, Version, CreatedAt, CreatedByAccountName, CreatedByDisplayName,
                 UpdatedAt, UpdatedByAccountName, UpdatedByDisplayName)
            VALUES
                ({"WIP"}, {"SO-LEGACY"}, {"PN-LEGACY"}, {"Customer"}, {"General"}, {legacyBody},
                 {false}, {0L}, {createdAt}, {"TEST\\legacy"}, {"Legacy User"},
                 {createdAt}, {"TEST\\legacy"}, {"Legacy User"})
            """);

        await migrator.MigrateAsync();

        var comment = await db.ShipmentComments.AsNoTracking().SingleAsync();
        Assert.Equal(legacyBody, comment.Body);
        Assert.Equal("Legacy User", comment.AuthorDisplayName);
        Assert.True(comment.IsLegacyImport);
    }

    [Fact]
    public async Task Posting_comment_preserves_legacy_note_and_updates_latest_preview()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync(comments: "Original spreadsheet note");

        var posted = await fixture.Service.PostAsync(
            shipment.Id,
            new QualityShipmentCommentCreateDto("Package is ready for @two to review."),
            fixture.Admin,
            default);
        var thread = await fixture.Service.ListAsync(shipment.Id, null, fixture.Admin, default);
        var refreshed = await fixture.Db.Shipments.SingleAsync(candidate => candidate.Id == shipment.Id);

        Assert.NotNull(posted);
        Assert.NotNull(thread);
        Assert.Equal(2, thread.Count);
        Assert.True(thread[0].IsLegacyImport);
        Assert.Equal("Original spreadsheet note", thread[0].Body);
        Assert.Equal("Package is ready for @two to review.", thread[1].Body);
        Assert.Equal(thread[1].Body, refreshed.Comments);
        Assert.Equal(2, refreshed.Version);
    }

    [Fact]
    public async Task Mentions_notify_each_permitted_recipient_once_and_can_be_marked_read()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync();

        var mentionable = await fixture.Service.MentionableUsersAsync(shipment.Id, fixture.Admin);
        Assert.NotNull(mentionable);
        Assert.Contains(mentionable, user => user.UserId == 2 && user.MentionHandle == "two");

        await fixture.Service.PostAsync(
            shipment.Id,
            new QualityShipmentCommentCreateDto("Please review, @two. Repeating (@TWO) should not duplicate it. @nobody is ignored."),
            fixture.Admin,
            default);

        var recipient = fixture.Access(2, "TEST\\two", "Person Two", canEdit: false, teamAccess: true);
        var notifications = await fixture.Service.NotificationsAsync(false, recipient);
        Assert.Single(notifications);
        Assert.Equal(shipment.Id, notifications[0].ShipmentId);
        Assert.Equal("Quality Admin", notifications[0].ActorDisplayName);
        Assert.Null(notifications[0].ReadAt);

        Assert.True(await fixture.Service.MarkNotificationReadAsync(notifications[0].Id, recipient));
        Assert.Empty(await fixture.Service.NotificationsAsync(true, recipient));

        shipment.AssignedGroupId = 20;
        await fixture.Db.SaveChangesAsync();
        Assert.Empty(await fixture.Service.NotificationsAsync(false, recipient));
        Assert.Single(await fixture.Db.MentionNotifications.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData("Please review, @two.", true)]
    [InlineData("Please review (@TWO).", true)]
    [InlineData("Not a mention: contact@two.com or @two-unknown.", false)]
    [InlineData("Not a mention: user@two or @@two.", false)]
    [InlineData("No access to the shipment: @three.", false)]
    public async Task Mention_tokens_handle_sentence_punctuation_without_notifying_partial_matches(
        string body, bool shouldNotify)
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync();
        await fixture.Service.PostAsync(shipment.Id, new(body), fixture.Admin);
        Assert.Equal(shouldNotify, await fixture.Db.MentionNotifications.AnyAsync());
    }

    [Fact]
    public async Task Mention_signals_Delivery_only_after_the_comment_and_notification_commit()
    {
        var signal = new RecordingSignal();
        await using var fixture = await CommentFixture.CreateAsync(signal);
        var shipment = await fixture.AddShipmentAsync();
        signal.OnWake = () =>
        {
            Assert.Null(fixture.Db.Database.CurrentTransaction);
            Assert.Single(fixture.Db.MentionNotifications.AsNoTracking());
        };

        await fixture.Service.PostAsync(
            shipment.Id,
            new QualityShipmentCommentCreateDto("@two please review this shipment."),
            fixture.Admin,
            default);

        Assert.Equal(1, signal.Count);
        Assert.Null((await fixture.Db.MentionNotifications.SingleAsync()).PortalPushPublishedAt);
    }

    [Fact]
    public async Task Worker_retries_unavailable_Portal_and_can_publish_later_rows_without_duplicates()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync();
        await fixture.Service.PostAsync(shipment.Id, new("First for @two."), fixture.Admin);
        await fixture.Service.PostAsync(shipment.Id, new("Second for @two."), fixture.Admin);

        var push = new RecordingPushPublisher(request => request.Body!.StartsWith("Second", StringComparison.Ordinal));
        await using var services = fixture.CreateDeliveryServices(push);
        using var signal = new QualityMentionDeliverySignal();
        using var worker = CreateWorker(services, signal);
        Assert.Equal(1, await worker.PublishPendingAsync());
        Assert.Equal(2, push.Notifications.Count);
        Assert.Equal("TEST\\two", push.Notifications[0].RecipientAccountName);
        Assert.Equal("Quality Admin mentioned you in Quality", push.Notifications[0].Title);
        var pending = await fixture.Db.MentionNotifications.AsNoTracking().SingleAsync(notification => notification.PortalPushPublishedAt == null);
        Assert.Equal($"/#/shipping-status?shipment={shipment.Id}&comments=1&notification={pending.Id}&status=open", push.Notifications[0].TargetPath);
        var recipient = fixture.Access(2, "TEST\\two", "Person Two", canEdit: false, teamAccess: true);
        Assert.Equal(2, (await fixture.Service.NotificationsAsync(true, recipient)).Count);

        push.Accept = _ => true;
        // A fresh worker discovers pending rows even if the in-memory wakeup was lost.
        using var restarted = CreateWorker(services, signal);
        Assert.Equal(1, await restarted.PublishPendingAsync());
        Assert.Equal(0, await restarted.PublishPendingAsync());
        Assert.Equal(push.Notifications[0].SourceNotificationKey, push.Notifications[2].SourceNotificationKey);
        Assert.Equal(3, push.Notifications.Count);
    }

    [Fact]
    public async Task Worker_does_not_replay_read_or_no_longer_authorized_mentions()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync();
        await fixture.Service.PostAsync(shipment.Id, new("Read this @two"), fixture.Admin);
        var recipient = fixture.Access(2, "TEST\\two", "Person Two", canEdit: false, teamAccess: true);
        await fixture.Service.MarkAllNotificationsReadAsync(recipient);
        await fixture.Service.PostAsync(shipment.Id, new("Access will change @two"), fixture.Admin);
        shipment.AssignedGroupId = 20;
        await fixture.Db.SaveChangesAsync();

        var push = new RecordingPushPublisher(_ => true);
        await using var services = fixture.CreateDeliveryServices(push);
        using var signal = new QualityMentionDeliverySignal();
        using var worker = CreateWorker(services, signal);
        Assert.Equal(0, await worker.PublishPendingAsync());
        Assert.Empty(push.Notifications);
    }

    private static QualityPortalPushBridgeWorker CreateWorker(ServiceProvider services, QualityMentionDeliverySignal signal) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new PortalPushOptions()), TimeProvider.System,
            signal, NullLogger<QualityPortalPushBridgeWorker>.Instance, new TestEnvironment());

    [Theory]
    [InlineData(HttpStatusCode.Accepted, """{"notificationId":42}""", true)]
    [InlineData(HttpStatusCode.Accepted, """{"notificationId":0}""", false)]
    [InlineData(HttpStatusCode.Accepted, "<html>Unexpected proxy response</html>", false)]
    [InlineData(HttpStatusCode.OK, """{"notificationId":42}""", false)]
    [InlineData(HttpStatusCode.Unauthorized, "", false)]
    public async Task Publisher_only_confirms_delivery_on_a_valid_Portal_receipt(
        HttpStatusCode status, string response, bool delivered)
    {
        using var client = new HttpClient(new ReceiptHandler(status, response));
        var publisher = new PortalPushNotificationPublisher(client,
            Options.Create(new PortalPushOptions
            {
                Enabled = true,
                BaseUrl = "https://example.test",
                ProducerKey = "test-key"
            }),
            NullLogger<PortalPushNotificationPublisher>.Instance, new TestEnvironment());
        Assert.Equal(delivered, await publisher.PublishAsync(new(
            "quality-mention-42", "TEST\\two", "Quality mention", "@two needs review", "/#/shipping-status")));
    }

    private sealed class ReceiptHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/push/producers/quality-assurance/notifications", request.RequestUri!.AbsolutePath);
            Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("X-Arda-Push-Key")));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(response) });
        }
    }

    [Fact]
    public async Task Comment_thread_requires_field_permission_and_record_access()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync(assignedUserId: 2);
        var noCommentsPermission = new QualityAssuranceAccessProfile(
            2,
            "TEST\\two",
            "Person Two",
            ApplicationRoles.Viewer,
            [QualityAssurancePermissions.ModuleView, QualityAssurancePermissions.ShipmentsView],
            []);
        var otherQueue = fixture.Access(3, "TEST\\three", "Person Three", canEdit: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.ListAsync(shipment.Id, null, noCommentsPermission));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.ListAsync(shipment.Id, null, otherQueue));
    }

    [Fact]
    public async Task Unassigned_comment_thread_requires_quality_manager_permission_not_team_statistics()
    {
        await using var fixture = await CommentFixture.CreateAsync();
        var shipment = await fixture.AddShipmentAsync(comments: "Needs manager review", assignedUserId: null);
        shipment.AssignedGroupId = null;
        await fixture.Db.SaveChangesAsync();
        var teamViewer = fixture.Access(
            2,
            "TEST\\two",
            "Person Two",
            canEdit: false,
            teamAccess: true);
        var manager = teamViewer with
        {
            Permissions = [.. teamViewer.Permissions, QualityAssurancePermissions.ManagerReview]
        };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            fixture.Service.ListAsync(shipment.Id, null, teamViewer));
        var comments = await fixture.Service.ListAsync(shipment.Id, null, manager);
        Assert.NotNull(comments);
        Assert.Single(comments);
    }

    private sealed class CommentFixture : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private readonly TestAccessStore directory;

        private CommentFixture(
            SqliteConnection connection,
            QualityAssuranceDbContext db,
            IQualityMentionDeliverySignal? signal)
        {
            this.connection = connection;
            Db = db;
            directory = new TestAccessStore();
            Service = new QualityShipmentCommentService(
                db,
                directory,
                new QualityTeamService(db, directory),
                signal);
            Admin = Access(99, "TEST\\admin", "Quality Admin", canEdit: true, viewAll: true);
        }

        public QualityAssuranceDbContext Db { get; }
        public QualityShipmentCommentService Service { get; }
        public QualityAssuranceAccessProfile Admin { get; }

        public static async Task<CommentFixture> CreateAsync(
            IQualityMentionDeliverySignal? signal = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new QualityAssuranceDbContext(new DbContextOptionsBuilder<QualityAssuranceDbContext>()
                .UseSqlite(connection)
                .Options);
            await db.Database.EnsureCreatedAsync();
            db.Teams.Add(new QualityTeam
            {
                Id = 10,
                Name = "Quality",
                Version = 1,
                CreatedBy = "TEST\\admin",
                UpdatedBy = "TEST\\admin",
                Members =
                [
                    new QualityTeamMember { AppUserId = 2, AccountName = "TEST\\two", DisplayName = "Person Two", IsManager = true, AddedBy = "TEST\\admin" },
                    new QualityTeamMember { AppUserId = 99, AccountName = "TEST\\admin", DisplayName = "Quality Admin", IsManager = true, AddedBy = "TEST\\admin" }
                ]
            });
            await db.SaveChangesAsync();
            return new CommentFixture(connection, db, signal);
        }

        public ServiceProvider CreateDeliveryServices(IArdaPushNotificationPublisher publisher) =>
            new ServiceCollection()
                .AddDbContext<QualityAssuranceDbContext>(options => options.UseSqlite(connection))
                .AddSingleton<IQualityAssuranceAccessStore>(directory)
                .AddSingleton(publisher)
                .AddScoped<QualityTeamService>()
                .AddScoped<QualityShipmentCommentService>()
                .BuildServiceProvider();

        public async Task<QualityShipment> AddShipmentAsync(string? comments = null, int? assignedUserId = 99)
        {
            var shipment = new QualityShipment
            {
                SalesOrderNumber = "SO-COMMENT",
                PartNumber = "PN-COMMENT",
                Customer = "Customer",
                TaskType = "General",
                Comments = comments,
                AssignedGroupId = 10,
                AssignedGroupName = "Quality",
                AssignedUserId = assignedUserId,
                IsOperationalTeamAssignment = true,
                Version = 1,
                CreatedByAccountName = Admin.AccountName,
                CreatedByDisplayName = Admin.DisplayName,
                UpdatedByAccountName = Admin.AccountName,
                UpdatedByDisplayName = Admin.DisplayName
            };
            if (!string.IsNullOrWhiteSpace(comments))
            {
                shipment.CommentThread.Add(new QualityShipmentComment
                {
                    Body = comments,
                    AuthorUserId = Admin.UserId,
                    AuthorAccountName = Admin.AccountName,
                    AuthorDisplayName = Admin.DisplayName,
                    CreatedAt = shipment.UpdatedAt,
                    IsLegacyImport = true
                });
            }
            Db.Shipments.Add(shipment);
            await Db.SaveChangesAsync();
            return shipment;
        }

        public QualityAssuranceAccessProfile Access(
            int userId,
            string accountName,
            string displayName,
            bool canEdit,
            bool viewAll = false,
            bool teamAccess = false)
        {
            var permissions = new List<string>
            {
                QualityAssurancePermissions.ModuleView,
                QualityAssurancePermissions.ShipmentsView,
                QualityAssurancePermissions.CommentsView
            };
            if (canEdit) permissions.Add(QualityAssurancePermissions.CommentsEdit);
            if (viewAll) permissions.Add(QualityAssurancePermissions.ShipmentsViewAll);
            if (teamAccess) permissions.Add(QualityAssurancePermissions.TeamDashboardView);
            return new QualityAssuranceAccessProfile(
                userId,
                accountName,
                displayName,
                canEdit ? ApplicationRoles.Editor : ApplicationRoles.Viewer,
                permissions,
                teamAccess ? [new QualityAssuranceAccessGroup(10, "Quality")] : []);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class RecordingPushPublisher(Func<ArdaPushNotificationRequest, bool> accept) : IArdaPushNotificationPublisher
    {
        public Func<ArdaPushNotificationRequest, bool> Accept { get; set; } = accept;
        public List<ArdaPushNotificationRequest> Notifications { get; } = [];

        public Task<bool> PublishAsync(
            ArdaPushNotificationRequest notification,
            CancellationToken cancellationToken = default)
        {
            Notifications.Add(notification);
            return Task.FromResult(Accept(notification));
        }
    }

    private sealed class RecordingSignal : IQualityMentionDeliverySignal
    {
        public int Count { get; private set; }
        public Action? OnWake { get; set; }
        public void Wake()
        {
            Count++;
            OnWake?.Invoke();
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Quality tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class TestAccessStore : IQualityAssuranceAccessStore
    {
        private readonly IReadOnlyList<QualityDirectoryUser> users =
        [
            new QualityDirectoryUser(2, "TEST\\two", "Person Two", []),
            new QualityDirectoryUser(3, "TEST\\three", "Person Three", []),
            new QualityDirectoryUser(99, "TEST\\admin", "Quality Admin", [])
        ];

        public Task<QualityAssuranceAccessProfile?> FindAccessAsync(string accountName, CancellationToken cancellationToken = default)
        {
            var normalized = WindowsAccountNames.Normalize(accountName);
            QualityAssuranceAccessProfile? access = normalized?.ToUpperInvariant() switch
            {
                "TEST\\TWO" => Profile(2, "TEST\\two", "Person Two", teamAccess: true),
                "TEST\\THREE" => Profile(3, "TEST\\three", "Person Three"),
                "TEST\\ADMIN" => Profile(99, "TEST\\admin", "Quality Admin", canEdit: true, viewAll: true),
                _ => null
            };
            return Task.FromResult(access);
        }

        public Task<IReadOnlyList<QualityDirectoryGroup>> GetGroupsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryGroup>>([]);

        public Task<IReadOnlyList<QualityDirectoryGroup>> GetGroupsWithPermissionAsync(
            string permissionKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryGroup>>([]);

        public Task<IReadOnlyList<QualityDirectoryUser>> GetUsersAsync(int? groupId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(users);

        public Task<IReadOnlyList<QualityDirectoryUser>> GetUsersWithPermissionAsync(
            string permissionKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(users);

        private static QualityAssuranceAccessProfile Profile(
            int id,
            string accountName,
            string displayName,
            bool canEdit = false,
            bool viewAll = false,
            bool teamAccess = false)
        {
            var permissions = new List<string>
            {
                QualityAssurancePermissions.ModuleView,
                QualityAssurancePermissions.ShipmentsView,
                QualityAssurancePermissions.CommentsView
            };
            if (canEdit) permissions.Add(QualityAssurancePermissions.CommentsEdit);
            if (viewAll) permissions.Add(QualityAssurancePermissions.ShipmentsViewAll);
            if (teamAccess) permissions.Add(QualityAssurancePermissions.TeamDashboardView);
            return new QualityAssuranceAccessProfile(
                id,
                accountName,
                displayName,
                canEdit ? ApplicationRoles.Editor : ApplicationRoles.Viewer,
                permissions,
                teamAccess ? [new QualityAssuranceAccessGroup(10, "Quality")] : []);
        }
    }
}
