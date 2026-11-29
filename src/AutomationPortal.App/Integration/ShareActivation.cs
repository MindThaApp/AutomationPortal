using AutomationPortal.Core;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;

namespace AutomationPortal.App.Integration;

/// <summary>
/// When Windows starts Automation Portal from the Share sheet, turns what was shared into launch arguments
/// (<c>--share-file</c>, <c>--share-link</c>, <c>--share-text</c>) so a running copy can be handed the same request.
/// Reads only: nothing shared is opened for writing, moved or changed.
/// </summary>
public static class ShareActivation
{
    /// <summary>The extra arguments for a Share sheet launch, or an empty list when this launch isn't one.</summary>
    public static IReadOnlyList<string> ReadArguments()
    {
        if (!PackageIdentity.IsPackaged) return Array.Empty<string>();
        try { return Task.Run(ReadAsync).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            AppLog.Write("Reading the shared items failed: " + ex.Message);
            return Array.Empty<string>();
        }
    }

    private static async Task<IReadOnlyList<string>> ReadAsync()
    {
        if (Windows.ApplicationModel.AppInstance.GetActivatedEventArgs() is not IShareTargetActivatedEventArgs share) return Array.Empty<string>();
        var operation = share.ShareOperation;
        var args = new List<string>();
        try
        {
            var data = operation.Data;
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                foreach (var item in await data.GetStorageItemsAsync())
                {
                    var path = item.Path;
                    if (string.IsNullOrEmpty(path) || !LaunchArguments.SharePathOk(path) || !(File.Exists(path) || Directory.Exists(path))) continue;
                    args.Add("--share-file");
                    args.Add(path);
                }
            }
            if (args.Count == 0 && data.Contains(StandardDataFormats.WebLink))
            {
                var link = await data.GetWebLinkAsync();
                if (link is not null) { args.Add("--share-link"); args.Add(link.AbsoluteUri); }
            }
            if (args.Count == 0 && data.Contains(StandardDataFormats.Text))
            {
                var text = await data.GetTextAsync();
                if (!string.IsNullOrEmpty(text)) { args.Add("--share-text"); args.Add(text); }
            }
        }
        finally { try { operation.ReportCompleted(); } catch { } }
        return args;
    }
}
