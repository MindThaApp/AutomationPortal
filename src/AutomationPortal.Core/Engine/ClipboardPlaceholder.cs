namespace AutomationPortal.Core;

/// <summary>
/// What a preview or Peek sees when the clipboard holds an image: a short text instead of the image, because reading the image for
/// real saves it as a file and a preview writes nothing.
/// </summary>
public static class ClipboardPlaceholder
{
    /// <summary>The text "Image on the clipboard", in the current language.</summary>
    public static ContentValue ImageOnClipboard() => ContentValue.Text(Strings.Get("Clipboard_ImagePlaceholder"));

    /// <summary>The value is the placeholder (so it must not be kept for a real run, which reads the clipboard itself).</summary>
    public static bool Is(ContentValue value) => value.Count == 1 && value.AsText() == Strings.Get("Clipboard_ImagePlaceholder");
}
