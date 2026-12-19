using System.Runtime.InteropServices;
using Windows.Services.Store;
using WinRT.Interop;

namespace Tomos;

public enum SupporterPurchaseOutcome
{
    Purchased,
    AlreadyPurchased,
    Cancelled,
    NotPackaged,
    Error
}

public sealed record SupporterPurchaseResult(
    SupporterPurchaseOutcome Outcome,
    string? Message = null
);

/// Manages the optional one-time lifetime "Tomos Supporter" ($2.99) Microsoft Store durable add-on.
/// Update SupporterAddOnStoreId & StoreProductUrl once Tomos is created in Microsoft Partner Center.
public sealed class SupporterStore
{
    public const string SupporterAddOnStoreId = "TOMOS_SUPPORTER_STORE_ID";
    public const string SupporterPriceDisplay = "$2.99";
    public const string StoreProductUrl = "ms-windows-store://publisher/?name=mauneven";

    private bool _isSupporter;
    private string _formattedPrice = SupporterPriceDisplay;

    public bool IsSupporter => _isSupporter;
    public string FormattedPrice => _formattedPrice;

    public event Action<bool>? EntitlementChanged;

    private const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);

    private static bool HasPackageIdentity()
    {
        try
        {
            uint len = 0;
            int rc = GetCurrentPackageFullName(ref len, IntPtr.Zero);
            return rc != AppModelErrorNoPackage;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> RefreshEntitlementAsync(IntPtr ownerHwnd)
    {
        if (!HasPackageIdentity())
        {
            SetSupporter(false);
            return false;
        }

        try
        {
            var context = StoreContext.GetDefault();
            if (ownerHwnd != IntPtr.Zero)
                InitializeWithWindow.Initialize(context, ownerHwnd);

            var license = await context.GetAppLicenseAsync();
            bool owned = false;
            if (license?.AddOnLicenses is not null)
            {
                foreach (var kv in license.AddOnLicenses)
                {
                    var addOn = kv.Value;
                    if (addOn is not null && addOn.IsActive)
                    {
                        if (string.Equals(addOn.SkuStoreId, SupporterAddOnStoreId, StringComparison.OrdinalIgnoreCase)
                            || kv.Key.StartsWith(SupporterAddOnStoreId, StringComparison.OrdinalIgnoreCase))
                        {
                            owned = true;
                            break;
                        }
                    }
                }
            }

            try
            {
                var query = await context.GetStoreProductsAsync(new[] { "Durable" }, new[] { SupporterAddOnStoreId });
                if (query?.Products is not null && query.Products.TryGetValue(SupporterAddOnStoreId, out var prod))
                {
                    var p = prod.Price?.FormattedPrice;
                    if (!string.IsNullOrWhiteSpace(p))
                        _formattedPrice = p;
                }
            }
            catch { }

            SetSupporter(owned);
            return owned;
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"SupporterStore RefreshEntitlement error: {ex.Message}");
            return _isSupporter;
        }
    }

    public async Task<SupporterPurchaseResult> PurchaseAsync(IntPtr ownerHwnd)
    {
        if (!HasPackageIdentity())
            return new SupporterPurchaseResult(SupporterPurchaseOutcome.NotPackaged);

        try
        {
            var context = StoreContext.GetDefault();
            if (ownerHwnd != IntPtr.Zero)
                InitializeWithWindow.Initialize(context, ownerHwnd);

            var res = await context.RequestPurchaseAsync(SupporterAddOnStoreId);
            switch (res.Status)
            {
                case StorePurchaseStatus.Succeeded:
                    SetSupporter(true);
                    return new SupporterPurchaseResult(SupporterPurchaseOutcome.Purchased);
                case StorePurchaseStatus.AlreadyPurchased:
                    SetSupporter(true);
                    return new SupporterPurchaseResult(SupporterPurchaseOutcome.AlreadyPurchased);
                case StorePurchaseStatus.NotPurchased:
                    return new SupporterPurchaseResult(SupporterPurchaseOutcome.Cancelled);
                default:
                    return new SupporterPurchaseResult(
                        SupporterPurchaseOutcome.Error,
                        res.ExtendedError?.Message ?? res.Status.ToString());
            }
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"SupporterStore Purchase error: {ex.Message}");
            return new SupporterPurchaseResult(SupporterPurchaseOutcome.Error, ex.Message);
        }
    }

    private void SetSupporter(bool value)
    {
        if (_isSupporter == value) return;
        _isSupporter = value;
        EntitlementChanged?.Invoke(value);
    }
}
