namespace AutomationPortal.Core;

/// <summary>What the Windows Share sheet handed to Automation Portal, and which shortcuts suit it best.</summary>
public sealed record ShareItems(IReadOnlyList<string> Files, string? Text, bool IsLink)
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".avif", ".ico" };

    public static ShareItems From(LaunchCommand launch) => new(launch.ShareFiles, launch.ShareText, launch.ShareIsLink);

    public bool IsEmpty => Files.Count == 0 && string.IsNullOrEmpty(Text);

    /// <summary>The kind of thing shared, used to pick the icon and wording.</summary>
    public ContentKind Kind =>
        Files.Count > 0
            ? (Files.All(f => ImageExtensions.Contains(Path.GetExtension(f))) ? ContentKind.Image
                : Files.All(Directory.Exists) ? ContentKind.Folder : ContentKind.File)
            : IsLink ? ContentKind.Url : ContentKind.Text;

    /// <summary>The input the chosen shortcut runs with. Files are passed by path and only read.</summary>
    public ContentValue ToContent() =>
        Files.Count > 0 ? ContentValue.Files(Files)
        : IsLink && Uri.TryCreate(Text, UriKind.Absolute, out var uri) ? ContentValue.Url(uri)
        : ContentValue.Text(Text ?? "");

    /// <summary>Does the shortcut say it accepts this kind of shared thing?</summary>
    public bool Fits(Shortcut s)
    {
        if (s.AcceptsInput.Count == 0) return false;
        if (s.AcceptsInput.Contains(ContentKind.Any)) return true;
        var kinds = Kind switch
        {
            ContentKind.Image => new[] { ContentKind.Image, ContentKind.File },
            ContentKind.Folder => new[] { ContentKind.Folder, ContentKind.File },
            ContentKind.File => new[] { ContentKind.File, ContentKind.Folder },
            ContentKind.Url => new[] { ContentKind.Url, ContentKind.Text },
            _ => new[] { ContentKind.Text },
        };
        return kinds.Any(s.AcceptsInput.Contains);
    }

    /// <summary>Shortcuts that fit first, then the Send to ones and pinned ones, then the rest by name. Nothing is hidden.</summary>
    public IReadOnlyList<Shortcut> Rank(IEnumerable<Shortcut> shortcuts) =>
        shortcuts.OrderByDescending(Fits).ThenByDescending(s => s.ShowInSendTo).ThenByDescending(s => s.Pinned)
                 .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}
