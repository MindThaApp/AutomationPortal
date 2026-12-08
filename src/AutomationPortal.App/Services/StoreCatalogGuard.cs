using AutomationPortal.App.Logic;

namespace AutomationPortal.App.Services;

public sealed record StoreCatalogResult(IReadOnlyList<string> ProductIds, Exception? ExtendedError)
{
    public bool Contains(string storeId) => ProductIds.Any(id => AddOnIds.Matches(id, storeId));
}

public sealed record StoreCurrentAppResult(string? StoreId, Exception? ExtendedError)
{
    public bool Matches(string storeId) => !string.IsNullOrWhiteSpace(StoreId) && AddOnIds.Matches(StoreId, storeId);
}

public interface IStoreCatalogProbe
{
    Task<StoreCatalogResult> GetAssociatedProductsAsync(IReadOnlyList<string> productKinds);
    Task<StoreCurrentAppResult> GetProductForCurrentAppAsync();
    Task<PurchaseStatus> RequestPurchaseAsync(string storeId);
}

/// <summary>
/// Pre-purchase Store catalogue check. Queries associated products (and current-app SKU fallback) before
/// calling <c>RequestPurchaseAsync</c>, skipping purchase UI and recording a PII-free breadcrumb when unavailable.
/// </summary>
public static class StoreCatalogGuard
{
    public static readonly string[] ProductKinds =
        ["Durable", "Consumable", "UnmanagedConsumable", "Subscription"];

    private const int CatalogAvailabilityDataNotFoundHResult = unchecked((int)0x803F6107);

    public static bool IsCatalogUnavailableError(Exception? error)
    {
        for (var cur = error; cur is not null; cur = cur.InnerException)
        {
            if (cur.HResult == CatalogAvailabilityDataNotFoundHResult) return true;
            var text = cur.Message;
            if (!string.IsNullOrEmpty(text) && (
                text.Contains("0x803F6107", StringComparison.OrdinalIgnoreCase)
                || text.Contains("803F6107", StringComparison.OrdinalIgnoreCase)
                || text.Contains("PEX-CatalogAvailabilityDataNotFound", StringComparison.OrdinalIgnoreCase)
                || text.Contains("CatalogAvailabilityDataNotFound", StringComparison.OrdinalIgnoreCase)
                || text.Contains("CatalogAvailability", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    public static async Task<PurchaseStatus> PurchaseAsync(
        string storeId,
        IStoreCatalogProbe probe,
        Action<string, string?>? recordStoreBreadcrumb = null)
    {
        try
        {
            var associated = await probe.GetAssociatedProductsAsync(ProductKinds).ConfigureAwait(false);
            if (associated.ExtendedError is { } assocErr)
            {
                AppLog.Write($"Store: catalog check error for {storeId}: {assocErr.Message}");
                if (IsCatalogUnavailableError(assocErr))
                {
                    recordStoreBreadcrumb?.Invoke("Store purchase skipped: catalog unavailable", storeId);
                    return PurchaseStatus.CatalogUnavailable;
                }
            }
            else if (associated.Contains(storeId))
            {
                recordStoreBreadcrumb?.Invoke("Store purchase starting", storeId);
                return await probe.RequestPurchaseAsync(storeId).ConfigureAwait(false);
            }

            var current = await probe.GetProductForCurrentAppAsync().ConfigureAwait(false);
            if (current.ExtendedError is null && current.Matches(storeId))
            {
                recordStoreBreadcrumb?.Invoke("Store purchase starting (current app SKU)", storeId);
                return await probe.RequestPurchaseAsync(storeId).ConfigureAwait(false);
            }

            if (current.ExtendedError is { } curErr)
                AppLog.Write($"Store: current-app SKU check error for {storeId}: {curErr.Message}");
            else
                AppLog.Write($"Store: SKU {storeId} absent from Store catalog; skipping RequestPurchaseAsync.");

            recordStoreBreadcrumb?.Invoke("Store purchase skipped: SKU unavailable in catalog", storeId);
            return PurchaseStatus.CatalogUnavailable;
        }
        catch (Exception ex)
        {
            AppLog.Write($"Store: catalog check failed for {storeId}: {ex.Message}");
            if (IsCatalogUnavailableError(ex))
            {
                recordStoreBreadcrumb?.Invoke("Store purchase skipped: catalog unavailable exception", storeId);
                return PurchaseStatus.CatalogUnavailable;
            }
            recordStoreBreadcrumb?.Invoke("Store purchase skipped: catalog check failed", storeId);
            return PurchaseStatus.Failed;
        }
    }
}
