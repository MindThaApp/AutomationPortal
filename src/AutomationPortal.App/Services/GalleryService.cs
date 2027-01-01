using AutomationPortal.App.Logic;
using AutomationPortal.Core;

namespace AutomationPortal.App.Services;

public sealed class GalleryItem
{
    public required string FilePath { get; init; }
    public required Shortcut Shortcut { get; init; }
}

public sealed class GallerySection
{
    public required string Title { get; init; }
    public required IReadOnlyList<GalleryItem> Items { get; init; }
}

/// <summary>Reads the starter shortcuts that ship next to the app: <c>gallery\*.autoportal</c> with an optional <c>gallery\index.json</c>.</summary>
public sealed class GalleryService
{
    private readonly object _loadGate = new();

    public GalleryService(string? folder = null)
    {
        Folder = folder ?? Path.Combine(AppContext.BaseDirectory, "gallery");
    }

    public string Folder { get; }
    public bool FolderExists => Directory.Exists(Folder);
    /// <summary>What <see cref="Load"/> couldn't read, one line each, for the Gallery page.</summary>
    public List<string> Problems { get; } = new();

    public Task<IReadOnlyList<GallerySection>> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(Load, cancellationToken);

    public IReadOnlyList<GallerySection> Load()
    {
        lock (_loadGate)
        {
            Problems.Clear();
            if (!FolderExists) return Array.Empty<GallerySection>();

            List<string> files;
            try { files = Directory.EnumerateFiles(Folder, "*.autoportal", SearchOption.TopDirectoryOnly).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problems.Add(ex.Message); return Array.Empty<GallerySection>(); }
            string? indexJson = null;
            var indexPath = Path.Combine(Folder, "index.json");
            try { if (File.Exists(indexPath)) indexJson = File.ReadAllText(indexPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Gallery index: " + ex.Message); }   // only the order and headings are lost

            var plan = GalleryIndex.Arrange(files, GalleryIndex.Parse(indexJson));
            var sections = new List<GallerySection>();
            foreach (var section in plan)
            {
                var items = new List<GalleryItem>();
                foreach (var file in section.Files)
                {
                    try { items.Add(new GalleryItem { FilePath = file, Shortcut = ShortcutPackage.Parse(File.ReadAllText(file)) }); }
                    catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException) { Problems.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
                }
                if (items.Count > 0) sections.Add(new GallerySection { Title = section.Title, Items = items });
            }
            return sections;
        }
    }
}
