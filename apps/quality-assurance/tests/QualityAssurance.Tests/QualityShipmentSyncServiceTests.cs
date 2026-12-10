using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using QualityAssurance.Api.Data;
using QualityAssurance.Api.Models;
using QualityAssurance.Api.Services;
using SonAero.Platform.Integrations;

namespace QualityAssurance.Tests;

public sealed class QualityShipmentSyncServiceTests
{
    [Fact]
    public async Task Exact_provider_match_updates_values_parts_link_and_shipped_status()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(
            new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var shipment = new QualityShipment
        {
            SalesOrderNumber = "SHIP-100",
            PartNumber = "OLD-PART",
            Customer = "Old Customer",
            TaskType = "General",
            Status = "Ready to Ship",
            HoldReason = "User-entered hold reason",
            Comments = "User-entered notes",
            AssignedGroupId = 20,
            AssignedGroupName = "Shipping",
            CreatedByAccountName = "TEST\\admin",
            CreatedByDisplayName = "Admin",
            UpdatedByAccountName = "TEST\\admin",
            UpdatedByDisplayName = "Admin",
            Version = 1,
            Parts =
            [
                new QualityShipmentPart
                {
                    PartNumber = "MANUAL-LINE",
                    Quantity = 1,
                    DisplayOrder = 0
                }
            ]
        };
        db.Shipments.Add(shipment);
        await db.SaveChangesAsync();
        var external = new QualityExternalShipment(
            "fulcrum-id-100",
            "SHIP-100",
            "shipped",
            new DateOnly(2026, 9, 10),
            new DateTimeOffset(2026, 9, 9, 15, 0, 0, TimeSpan.Zero),
            "Synced Customer",
            "PO-100",
            "https://fulcrum.example/shipments/fulcrum-id-100",
            [
                new QualityExternalShipmentPart("PART-A", 2, 12.50m, "line-a", "10"),
                new QualityExternalShipmentPart("PART-B", 3, 20m, "line-b", "20")
            ]);
        var service = new QualityShipmentSyncService(
            db,
            new StubProviderSource(),
            [new StubProvider(external)],
            TimeProvider.System,
            NullLogger<QualityShipmentSyncService>.Instance);

        Assert.True(await service.TrySyncShipmentAsync(shipment.Id, default));

        var saved = await db.Shipments.Include(candidate => candidate.Parts).SingleAsync();
        Assert.True(saved.IsShipped);
        Assert.Equal("Shipped", saved.Status);
        Assert.Equal(external.ShippedAt, saved.ShippedAt);
        Assert.Equal(20, saved.AssignedGroupId);
        Assert.Equal("fulcrum-id-100", saved.ExternalShipmentId);
        Assert.Equal("https://fulcrum.example/shipments/fulcrum-id-100", saved.ExternalShipmentUrl);
        Assert.Equal(new DateOnly(2026, 9, 10), saved.ShipDate);
        Assert.Equal("Synced Customer", saved.Customer);
        Assert.Equal("PO-100", saved.PurchaseOrderNumber);
        Assert.Equal(6m, saved.Quantity);
        Assert.Equal(85m, saved.DollarValue);
        Assert.Equal(3, saved.Parts.Count);
        Assert.Equal("User-entered hold reason", saved.HoldReason);
        Assert.Equal("User-entered notes", saved.Comments);
        Assert.Contains(saved.Parts, part => part.PartNumber == "MANUAL-LINE" && part.ExternalItemId is null);
        Assert.Contains(saved.Parts, part => part.PartNumber == "PART-A" && part.LineItemNumber == "10");
        Assert.Contains(await db.ShipmentAuditEntries.ToListAsync(), entry => entry.EventType == "ExternalShipped");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bulk_sync_uses_Fulcrum_date_even_if_already_closed_and_does_not_block_on_invalid_parts(bool alreadyClosed)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(
            new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var actualDate = new DateTimeOffset(2026, 9, 9, 20, 0, 0, TimeSpan.FromHours(-6));
        var localDate = alreadyClosed ? actualDate.ToUniversalTime() : (DateTimeOffset?)null;
        db.Shipments.Add(new QualityShipment
        {
            SalesOrderNumber = "SHIP-300", PartNumber = "MANUAL", Customer = "Customer",
            AssignedGroupId = 10, AssignedUserId = 2, IsShipped = alreadyClosed, ShippedAt = localDate,
            ShippedByAccountName = alreadyClosed ? "TEST\\operator" : null,
            Status = alreadyClosed ? "Shipped" : "Ready to Ship",
            Parts = [new() { PartNumber = "MANUAL", Quantity = 1 }]
        });
        await db.SaveChangesAsync();
        var provider = new StubProvider(new("fulcrum-id", "SHIP-300", " Shipped ", null, actualDate, null, null, null,
            [new("PART-A", 1.5m, null, "part-one")]));
        var service = new QualityShipmentSyncService(db, new StubProviderSource(), [provider],
            TimeProvider.System, NullLogger<QualityShipmentSyncService>.Instance);

        Assert.Equal(1, await service.SyncAllAsync(default));
        var closed = await db.Shipments.AsNoTracking().Include(shipment => shipment.Parts)
            .SingleAsync(shipment => shipment.IsShipped);
        Assert.Equal("Shipped", closed.Status);
        Assert.True(closed.ShippedAt!.Value.EqualsExact(actualDate));
        Assert.Equal(2, closed.AssignedUserId);
        Assert.Equal(alreadyClosed ? "TEST\\operator" : "SYSTEM\\Fulcrum", closed.ShippedByAccountName);
        Assert.Equal("MANUAL", Assert.Single(closed.Parts).PartNumber);
        Assert.Contains("Existing part lines were kept", closed.ExternalSyncError);
        Assert.Empty(await db.Shipments.Where(shipment => !shipment.IsShipped).ToListAsync());
        Assert.Single(await db.ShipmentAuditEntries.Where(entry => entry.FieldName == "shippedAt").ToListAsync());
        Assert.Equal(0, await service.SyncAllAsync(default));
    }

    [Fact]
    public async Task A_shipped_record_without_a_Fulcrum_date_closes_without_inventing_one_and_is_not_reopened()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(
            new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var shipment = new QualityShipment { SalesOrderNumber = "SHIP-400", Customer = "Customer", PartNumber = "PART-A" };
        db.Shipments.Add(shipment);
        await db.SaveChangesAsync();
        var provider = new StubProvider(new("fulcrum-id", "SHIP-400", "shipped", null, null, null, null, null, []));
        var service = new QualityShipmentSyncService(db, new StubProviderSource(), [provider],
            TimeProvider.System, NullLogger<QualityShipmentSyncService>.Instance);

        Assert.True(await service.TrySyncShipmentAsync(shipment.Id, default));
        Assert.True(shipment.IsShipped);
        Assert.Null(shipment.ShippedAt);
        var actual = new DateTimeOffset(2026, 9, 9, 22, 0, 0, TimeSpan.Zero);
        provider.Shipment = provider.Shipment with { ShippedAt = actual };
        Assert.Equal(1, await service.SyncAllAsync(default));
        provider.Shipment = provider.Shipment with { Status = "open", ShippedAt = null };
        await service.SyncAllAsync(default);
        Assert.True(shipment.IsShipped);
        Assert.Equal(actual, shipment.ShippedAt);
    }

    [Fact]
    public async Task Missing_external_ship_date_and_line_number_preserve_manual_values()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(
            new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var shipment = new QualityShipment
        {
            SalesOrderNumber = "SHIP-200",
            ShipperNumber = "SHIP-200",
            PartNumber = "PART-A",
            Customer = "Customer",
            TaskType = "General",
            Status = "WIP",
            ShipDate = new DateOnly(2026, 10, 31),
            CreatedByAccountName = "TEST\\admin",
            CreatedByDisplayName = "Admin",
            UpdatedByAccountName = "TEST\\admin",
            UpdatedByDisplayName = "Admin",
            Version = 1,
            Parts =
            [
                new QualityShipmentPart
                {
                    PartNumber = "PART-A",
                    Quantity = 2,
                    ExternalItemId = "line-a",
                    LineItemNumber = "A-10",
                    DisplayOrder = 0
                }
            ]
        };
        db.Shipments.Add(shipment);
        await db.SaveChangesAsync();
        var external = new QualityExternalShipment(
            "fulcrum-id-200",
            "SHIP-200",
            "open",
            null,
            null,
            "Customer",
            null,
            null,
            [new QualityExternalShipmentPart("PART-A", 2, null, "line-a")]);
        var service = new QualityShipmentSyncService(
            db,
            new StubProviderSource(),
            [new StubProvider(external)],
            TimeProvider.System,
            NullLogger<QualityShipmentSyncService>.Instance);

        Assert.True(await service.TrySyncShipmentAsync(shipment.Id, default));

        var saved = await db.Shipments.Include(candidate => candidate.Parts).SingleAsync();
        Assert.Equal(new DateOnly(2026, 10, 31), saved.ShipDate);
        Assert.Equal("A-10", Assert.Single(saved.Parts).LineItemNumber);
    }

    private sealed class StubProviderSource : IEnterpriseProviderSource
    {
        public Task<string> GetActiveProviderAsync(CancellationToken cancellationToken) =>
            Task.FromResult(EnterpriseProviderNames.Fulcrum);
    }

    private sealed class StubProvider(QualityExternalShipment shipment) : IQualityShipmentProvider
    {
        public QualityExternalShipment Shipment { get; set; } = shipment;
        public string ProviderName => EnterpriseProviderNames.Fulcrum;
        public string RouteName => EnterpriseDataRoutes.QualityRecords;

        public Task<IReadOnlyDictionary<string, QualityExternalShipment>> FindByShipperNumbersAsync(
            IReadOnlyCollection<string> shipperNumbers,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, QualityExternalShipment>>(
                new Dictionary<string, QualityExternalShipment>(StringComparer.OrdinalIgnoreCase)
                {
                    [Shipment.ShipperNumber] = Shipment
                });
    }
}
