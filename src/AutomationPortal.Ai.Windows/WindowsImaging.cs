using System.Runtime.InteropServices.WindowsRuntime;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using Microsoft.Graphics.Imaging;
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AutomationPortal.Ai.Windows;

/// <summary>
/// Windows AI imaging on a Copilot+ PC: <see cref="ImageObjectExtractor"/> for cut-outs and <see cref="TextRecognizer"/> for reading text.
/// Only created when the app has package identity. Needs a Copilot+ PC to run for real, so the automated tests use a fake
/// <see cref="IOnDeviceImaging"/>.
/// </summary>
public sealed class WindowsImaging : IOnDeviceImaging
{
    public static void Register()
    {
        if (PackageIdentity.IsPackaged) OnDeviceImaging.Provider ??= new WindowsImaging();
    }

    public Task<OnDeviceImagingState> GetStateAsync(CancellationToken ct)
    {
        if (!PackageIdentity.IsPackaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            return Task.FromResult(OnDeviceImagingState.NotSupported);
        var states = new[] { ImageObjectExtractor.GetReadyState(), TextRecognizer.GetReadyState() };
        if (states.Any(s => s == AIFeatureReadyState.DisabledByUser)) return Task.FromResult(OnDeviceImagingState.DisabledByUser);
        if (states.Any(s => s == AIFeatureReadyState.NotSupportedOnCurrentSystem)) return Task.FromResult(OnDeviceImagingState.NotSupported);
        return Task.FromResult(states.All(s => s == AIFeatureReadyState.Ready) ? OnDeviceImagingState.Ready : OnDeviceImagingState.NotReady);
    }

    public async Task<string?> EnsureReadyAsync(CancellationToken ct)
    {
        foreach (var op in new[] { ImageObjectExtractor.EnsureReadyAsync(), TextRecognizer.EnsureReadyAsync() })
        {
            using var reg = ct.Register(op.Cancel);
            var result = await op;
            if (result.Status != AIFeatureReadyResultState.Success)
                return string.IsNullOrWhiteSpace(result.ErrorDisplayText) ? Strings.Get("PhiSilicaBackend_Error_SetupFailed") : result.ErrorDisplayText;
        }
        return null;
    }

    private static async Task<SoftwareBitmap> DecodeAsync(byte[] image)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(image);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }

    public async Task<CutOutPicture?> RemoveBackgroundAsync(byte[] image, CancellationToken ct)
    {
        using var bitmap = await DecodeAsync(image);
        var extractor = await ImageObjectExtractor.CreateWithSoftwareBitmapAsync(bitmap);
        try
        {
            // The main subject is whatever sits at the middle of the picture.
            var hint = new ImageObjectExtractorHint(
                includeRects: null,
                includePoints: new[] { new global::Windows.Graphics.PointInt32 { X = bitmap.PixelWidth / 2, Y = bitmap.PixelHeight / 2 } },
                excludePoints: null);
            using var mask = extractor.GetSoftwareBitmapObjectMask(hint);
            using var cut = ApplyMask(bitmap, mask);
            if (cut is null) return null;
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(cut);
            await encoder.FlushAsync();
            var bytes = new byte[output.Size];
            output.Seek(0);
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
            return new CutOutPicture(bytes, cut.PixelWidth, cut.PixelHeight);
        }
        finally { extractor.Dispose(); }
    }

    /// <summary>A copy of the picture whose alpha comes from the mask (grey 0-255). Null when the mask selects nothing.</summary>
    private static SoftwareBitmap? ApplyMask(SoftwareBitmap source, SoftwareBitmap mask)
    {
        using var grey = SoftwareBitmap.Convert(mask, BitmapPixelFormat.Gray8);
        var w = source.PixelWidth; var h = source.PixelHeight;
        var pixels = new byte[w * h * 4];
        source.CopyToBuffer(pixels.AsBuffer());
        var m = new byte[grey.PixelWidth * grey.PixelHeight];
        grey.CopyToBuffer(m.AsBuffer());
        var any = false;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var mx = x * grey.PixelWidth / w; var my = y * grey.PixelHeight / h;
                var a = m[my * grey.PixelWidth + mx];
                if (a > 0) any = true;
                var i = (y * w + x) * 4;
                pixels[i] = (byte)(pixels[i] * a / 255);       // premultiplied alpha
                pixels[i + 1] = (byte)(pixels[i + 1] * a / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * a / 255);
                pixels[i + 3] = a;
            }
        if (!any) return null;
        var result = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        result.CopyFromBuffer(pixels.AsBuffer());
        return result;
    }

    public async Task<string?> RecognizeTextAsync(byte[] image, CancellationToken ct)
    {
        using var bitmap = await DecodeAsync(image);
        var buffer = ImageBuffer.CreateForSoftwareBitmap(bitmap);
        var recognizer = await TextRecognizer.CreateAsync();
        try
        {
            var result = recognizer.RecognizeTextFromImage(buffer);
            var lines = result.Lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
        }
        finally { recognizer.Dispose(); }
    }
}
