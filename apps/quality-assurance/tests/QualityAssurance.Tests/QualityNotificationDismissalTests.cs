using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QualityAssurance.Api.Auth;
using QualityAssurance.Api.Data;
using QualityAssurance.Api.Dtos;
using QualityAssurance.Api.Endpoints;
using QualityAssurance.Api.Models;
using QualityAssurance.Api.Services;
using SonAero.Platform.Security;

namespace QualityAssurance.Tests;

public sealed class QualityNotificationDismissalTests
{
    [Fact]
    public async Task Reading_a_local_mention_retains_it_until_explicit_dismissal()
    {
        await using var fixture = await Fixture.CreateAsync();
        var notification = await fixture.AddAsync();

        Assert.True(await fixture.Service.MarkNotificationReadAsync(notification.Id, fixture.Actor));

        var read = Assert.Single(await fixture.Service.NotificationsAsync(false, fixture.Actor));
        Assert.NotNull(read.ReadAt);
        Assert.False(read.PublishedToPortal);
        Assert.Empty(await fixture.Service.NotificationsAsync(true, fixture.Actor));
        Assert.Null((await fixture.ReadAsync(notification.Id)).DismissedAt);
        Assert.True(await fixture.Service.DismissNotificationAsync(notification.Id, fixture.Actor));
        Assert.Empty(await fixture.Service.NotificationsAsync(false, fixture.Actor));
        var dismissed = await fixture.ReadAsync(notification.Id);
        Assert.Equal(read.ReadAt, dismissed.ReadAt);
        Assert.NotNull(dismissed.DismissedAt);
        Assert.Null(dismissed.PortalPushPublishedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dismissal_is_idempotent_and_preserves_existing_read_and_delivery_timestamps(bool alreadyRead)
    {
        await using var fixture = await Fixture.CreateAsync();
        var historical = DateTimeOffset.Parse("2026-10-01T10:00:00-06:00");
        var notification = await fixture.AddAsync(readAt: alreadyRead ? historical : null, publishedAt: historical);

        Assert.True(await fixture.Service.DismissNotificationAsync(notification.Id, fixture.Actor));
        var first = await fixture.ReadAsync(notification.Id);
        Assert.NotNull(first.ReadAt);
        Assert.NotNull(first.DismissedAt);
        Assert.Equal(historical, first.PortalPushPublishedAt);
        if (alreadyRead) Assert.Equal(historical, first.ReadAt);
        else Assert.Equal(first.DismissedAt, first.ReadAt);

        Assert.True(await fixture.Service.DismissNotificationAsync(notification.Id, fixture.Actor));
        await fixture.Service.DismissAllNotificationsAsync(fixture.Actor);
        var repeated = await fixture.ReadAsync(notification.Id);
        Assert.Equal(first.ReadAt, repeated.ReadAt);
        Assert.Equal(first.DismissedAt, repeated.DismissedAt);
        Assert.Equal(first.PortalPushPublishedAt, repeated.PortalPushPublishedAt);
    }

    [Fact]
    public async Task Clear_includes_read_rows_beyond_the_page_but_only_currently_visible_recipient_rows()
    {
        await using var fixture = await Fixture.CreateAsync();
        var historical = DateTimeOffset.Parse("2026-10-01T10:00:00-06:00");
        for (var i = 0; i < 55; i++) await fixture.AddAsync(readAt: i % 2 == 0 ? historical : null);
        var hidden = await fixture.AddAsync(assignedUserId: 99);
        var anotherRecipient = await fixture.AddAsync(recipientId: 3);
        Assert.Equal(50, (await fixture.Service.NotificationsAsync(false, fixture.Actor)).Count);

        await fixture.Service.DismissAllNotificationsAsync(fixture.Actor);

        Assert.Empty(await fixture.Service.NotificationsAsync(false, fixture.Actor));
        var rows = await fixture.Db.MentionNotifications.AsNoTracking().ToListAsync();
        Assert.Equal(55, rows.Count(row => row.DismissedAt != null));
        Assert.All(rows.Where(row => row.DismissedAt != null), row => Assert.NotNull(row.ReadAt));
        Assert.Equal(28, rows.Count(row => row.ReadAt == historical));
        Assert.Null((await fixture.ReadAsync(hidden.Id)).ReadAt);
        Assert.Null((await fixture.ReadAsync(anotherRecipient.Id)).ReadAt);
        Assert.False(await fixture.Service.DismissNotificationAsync(hidden.Id, fixture.Actor));
        Assert.False(await fixture.Service.DismissNotificationAsync(anotherRecipient.Id, fixture.Actor));
        Assert.False(await fixture.Service.DismissNotificationAsync(long.MaxValue, fixture.Actor));
    }

    [Theory]
    [InlineData(QualityAssurancePermissions.ShipmentsView)]
    [InlineData(QualityAssurancePermissions.CommentsView)]
    public async Task Dismissal_requires_both_page_and_comment_permissions(string missing)
    {
        await using var fixture = await Fixture.CreateAsync();
        var notification = await fixture.AddAsync();
        var denied = fixture.Actor with { Permissions = fixture.Actor.Permissions.Where(value => value != missing).ToArray() };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.DismissNotificationAsync(notification.Id, denied));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.DismissAllNotificationsAsync(denied));
        Assert.Null((await fixture.ReadAsync(notification.Id)).DismissedAt);
    }

    [Fact]
    public async Task Mark_all_read_keeps_its_read_only_semantics()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddAsync();
        await fixture.AddAsync();

        await fixture.Service.MarkAllNotificationsReadAsync(fixture.Actor);

        Assert.Equal(2, (await fixture.Service.NotificationsAsync(false, fixture.Actor)).Count);
        Assert.Empty(await fixture.Service.NotificationsAsync(true, fixture.Actor));
        Assert.All(await fixture.Db.MentionNotifications.AsNoTracking().ToListAsync(), row => Assert.Null(row.DismissedAt));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fetch")]
    [InlineData("XMLHttpRequest,fetch")]
    public async Task Dismissal_endpoints_reject_untrusted_requests_before_accessing_the_service(string? requestedWith)
    {
        var context = new DefaultHttpContext();
        if (requestedWith is not null) context.Request.Headers[QualityRequestIntegrity.RequestedWithHeader] = requestedWith;

        var one = await QualityCommentEndpoints.DismissNotificationAsync(7, context.Request, context, null!, default);
        var all = await QualityCommentEndpoints.DismissAllNotificationsAsync(context.Request, context, null!, default);

        Assert.Equal("UntrustedMutationRequest", Assert.IsType<BadRequest<ErrorDto>>(one).Value!.Code);
        Assert.Equal("UntrustedMutationRequest", Assert.IsType<BadRequest<ErrorDto>>(all).Value!.Code);
    }

    [Fact]
    public async Task Trusted_endpoints_return_no_content_or_not_found_without_revealing_other_recipients()
    {
        await using var fixture = await Fixture.CreateAsync();
        var own = await fixture.AddAsync();
        var another = await fixture.AddAsync(recipientId: 3);
        var context = new DefaultHttpContext();
        context.Request.Headers[QualityRequestIntegrity.RequestedWithHeader] = QualityRequestIntegrity.RequestedWithValue;
        context.Items[QualityAssurancePolicies.AccessItem] = fixture.Actor;

        Assert.IsType<NoContent>(await QualityCommentEndpoints.DismissNotificationAsync(own.Id, context.Request, context, fixture.Service, default));
        Assert.IsType<NoContent>(await QualityCommentEndpoints.DismissNotificationAsync(own.Id, context.Request, context, fixture.Service, default));
        Assert.IsType<NotFound>(await QualityCommentEndpoints.DismissNotificationAsync(another.Id, context.Request, context, fixture.Service, default));
        Assert.IsType<NoContent>(await QualityCommentEndpoints.DismissAllNotificationsAsync(context.Request, context, fixture.Service, default));
        Assert.Null((await fixture.ReadAsync(another.Id)).DismissedAt);
    }

    [Fact]
    public async Task Both_dismissal_routes_keep_the_same_authorization_policies_as_read_routes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<QualityShipmentCommentService>();
        await using var app = builder.Build();
        app.MapGroup("/api").MapQualityCommentEndpoints();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Where(endpoint => endpoint.RoutePattern.RawText!.Contains("dismiss")).ToArray();

        Assert.Equal(2, endpoints.Length);
        Assert.All(endpoints, endpoint =>
        {
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(metadata => metadata.Policy);
            Assert.Contains(QualityAssurancePermissions.ShipmentsView, policies);
            Assert.Contains(QualityAssurancePermissions.CommentsView, policies);
            Assert.Contains("POST", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        });
    }

    private sealed class Fixture(SqliteConnection connection, QualityAssuranceDbContext db) : IAsyncDisposable
    {
        public QualityAssuranceDbContext Db { get; } = db;
        public QualityAssuranceAccessProfile Actor { get; } = new(2, "TEST\\two", "Person Two", ApplicationRoles.Viewer,
            [QualityAssurancePermissions.ModuleView, QualityAssurancePermissions.ShipmentsView, QualityAssurancePermissions.CommentsView], []);
        public QualityShipmentCommentService Service { get; } = new(db, new EmptyAccessStore(), new QualityTeamService(db, new EmptyAccessStore()));

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new QualityAssuranceDbContext(new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            return new(connection, db);
        }

        public async Task<QualityMentionNotification> AddAsync(int recipientId = 2, int assignedUserId = 2,
            DateTimeOffset? readAt = null, DateTimeOffset? publishedAt = null)
        {
            var shipment = new QualityShipment { AssignedUserId = assignedUserId, IsOperationalTeamAssignment = true };
            var comment = new QualityShipmentComment { Shipment = shipment, Body = "Review this shipment" };
            var notification = new QualityMentionNotification
            {
                RecipientUserId = recipientId, RecipientAccountName = $"TEST\\user{recipientId}",
                Comment = comment, ReadAt = readAt, PortalPushPublishedAt = publishedAt
            };
            Db.ShipmentComments.Add(comment);
            await Db.SaveChangesAsync();
            notification.ShipmentId = shipment.Id;
            Db.MentionNotifications.Add(notification);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return notification;
        }

        public Task<QualityMentionNotification> ReadAsync(long id) => Db.MentionNotifications.AsNoTracking().SingleAsync(row => row.Id == id);

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class EmptyAccessStore : IQualityAssuranceAccessStore
    {
        public Task<QualityAssuranceAccessProfile?> FindAccessAsync(string accountName, CancellationToken cancellationToken = default) =>
            Task.FromResult<QualityAssuranceAccessProfile?>(null);
        public Task<IReadOnlyList<QualityDirectoryGroup>> GetGroupsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryGroup>>([]);
        public Task<IReadOnlyList<QualityDirectoryGroup>> GetGroupsWithPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryGroup>>([]);
        public Task<IReadOnlyList<QualityDirectoryUser>> GetUsersAsync(int? groupId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryUser>>([]);
        public Task<IReadOnlyList<QualityDirectoryUser>> GetUsersWithPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QualityDirectoryUser>>([]);
    }
}
