using System.IO;
using System.Runtime.InteropServices;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using Xunit;

namespace AutomationPortal.App.Tests;

public class StoreCatalogGuardTests
{
    private sealed class FakeCatalogProbe : IStoreCatalogProbe
    {
        public StoreCatalogResult AssociatedResult { get; set; } = new(Array.Empty<string>(), null);
        public StoreCurrentAppResult CurrentAppResult { get; set; } = new(null, null);
        public PurchaseStatus NextPurchaseStatus { get; set; } = PurchaseStatus.Succeeded;
        public Exception? ThrowOnAssociated { get; set; }
        public IReadOnlyList<string>? QueriedKinds { get; private set; }
        public int CurrentAppQueries { get; private set; }
        public int RequestPurchaseCount { get; private set; }
        public string? LastPurchasedId { get; private set; }

        public Task<StoreCatalogResult> GetAssociatedProductsAsync(IReadOnlyList<string> productKinds)
        {
            QueriedKinds = productKinds.ToArray();
            if (ThrowOnAssociated is not null) throw ThrowOnAssociated;
            return Task.FromResult(AssociatedResult);
        }

        public Task<StoreCurrentAppResult> GetProductForCurrentAppAsync()
        {
            CurrentAppQueries++;
            return Task.FromResult(CurrentAppResult);
        }

        public Task<PurchaseStatus> RequestPurchaseAsync(string storeId)
        {
            RequestPurchaseCount++;
            LastPurchasedId = storeId;
            return Task.FromResult(NextPurchaseStatus);
        }
    }

    [Fact]
    public async Task Guard_queries_all_four_product_kinds_and_purchases_when_present()
    {
        var probe = new FakeCatalogProbe
        {
            AssociatedResult = new StoreCatalogResult([AddOnIds.Pro], null),
            NextPurchaseStatus = PurchaseStatus.Succeeded,
        };
        var breadcrumbs = new List<(string Msg, string? Id)>();

        var status = await StoreCatalogGuard.PurchaseAsync(AddOnIds.Pro, probe, (m, id) => breadcrumbs.Add((m, id)));

        Assert.Equal(PurchaseStatus.Succeeded, status);
        Assert.Equal(["Durable", "Consumable", "UnmanagedConsumable", "Subscription"], probe.QueriedKinds);
        Assert.Equal(1, probe.RequestPurchaseCount);
        Assert.Equal(AddOnIds.Pro, probe.LastPurchasedId);
        Assert.Equal(0, probe.CurrentAppQueries);
        Assert.Contains(breadcrumbs, b => b.Id == AddOnIds.Pro);
    }

    [Fact]
    public async Task Guard_skips_RequestPurchase_and_logs_breadcrumb_when_absent()
    {
        var probe = new FakeCatalogProbe
        {
            AssociatedResult = new StoreCatalogResult([AddOnIds.Plus], null),
            CurrentAppResult = new StoreCurrentAppResult(null, null),
        };
        var breadcrumbs = new List<(string Msg, string? Id)>();

        var status = await StoreCatalogGuard.PurchaseAsync(AddOnIds.Pro, probe, (m, id) => breadcrumbs.Add((m, id)));

        Assert.Equal(PurchaseStatus.CatalogUnavailable, status);
        Assert.Equal(0, probe.RequestPurchaseCount);
        Assert.Equal(1, probe.CurrentAppQueries);
        Assert.Single(breadcrumbs);
    }

    [Fact]
    public async Task Guard_skips_RequestPurchase_on_0x803F6107_ExtendedError()
    {
        var err = new COMException("PEX-CatalogAvailabilityDataNotFound", unchecked((int)0x803F6107));
        var probe = new FakeCatalogProbe
        {
            AssociatedResult = new StoreCatalogResult(Array.Empty<string>(), err),
        };
        var breadcrumbs = new List<(string Msg, string? Id)>();

        var status = await StoreCatalogGuard.PurchaseAsync(AddOnIds.Pro, probe, (m, id) => breadcrumbs.Add((m, id)));

        Assert.Equal(PurchaseStatus.CatalogUnavailable, status);
        Assert.Equal(0, probe.RequestPurchaseCount);
        Assert.Single(breadcrumbs);
    }

    [Fact]
    public async Task Guard_skips_RequestPurchase_when_GetAssociated_throws_catalog_error()
    {
        var probe = new FakeCatalogProbe
        {
            ThrowOnAssociated = new InvalidOperationException("Store returned 0x803F6107 PEX-CatalogAvailabilityDataNotFound"),
        };
        var breadcrumbs = new List<(string Msg, string? Id)>();

        var status = await StoreCatalogGuard.PurchaseAsync(AddOnIds.Pro, probe, (m, id) => breadcrumbs.Add((m, id)));

        Assert.Equal(PurchaseStatus.CatalogUnavailable, status);
        Assert.Equal(0, probe.RequestPurchaseCount);
        Assert.Single(breadcrumbs);
    }

    [Fact]
    public async Task Guard_falls_back_to_current_app_sku_when_associated_missing()
    {
        const string mainAppSku = "9PB9C8FHG105";
        var probe = new FakeCatalogProbe
        {
            AssociatedResult = new StoreCatalogResult(Array.Empty<string>(), null),
            CurrentAppResult = new StoreCurrentAppResult(mainAppSku + "/0010", null),
            NextPurchaseStatus = PurchaseStatus.AlreadyPurchased,
        };

        var status = await StoreCatalogGuard.PurchaseAsync(mainAppSku, probe);

        Assert.Equal(PurchaseStatus.AlreadyPurchased, status);
        Assert.Equal(1, probe.CurrentAppQueries);
        Assert.Equal(1, probe.RequestPurchaseCount);
    }

    [Fact]
    public void StoreClickMarker_tracks_and_clears_incomplete_store_clicks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ap-store-marker-" + Guid.NewGuid().ToString("N"));
        try
        {
            var marker = new StoreClickMarker(dir);
            Assert.Null(marker.TryConsumeIncomplete());

            marker.MarkStarted("purchase", AddOnIds.Pro);
            marker.Clear();
            Assert.Null(marker.TryConsumeIncomplete());

            marker.MarkStarted("purchase", AddOnIds.Plus);
            var incomplete = marker.TryConsumeIncomplete();
            Assert.NotNull(incomplete);
            Assert.Equal("purchase", incomplete!.Operation);
            Assert.Equal(AddOnIds.Plus, incomplete.StoreId);
            Assert.Null(marker.TryConsumeIncomplete());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void PlanText_returns_exact_non_modal_message_for_CatalogUnavailable()
    {
        var line = PlanText.PurchaseLine(new PurchaseReply(PurchaseStatus.CatalogUnavailable, Tier.Free));
        Assert.Equal("Pro isn't available to buy yet. We'll let you know", line);
    }
}
