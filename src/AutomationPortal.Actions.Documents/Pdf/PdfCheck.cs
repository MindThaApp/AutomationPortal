using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace AutomationPortal.Actions.Documents;

/// <summary>What a PDF is about to be read for: each goes through other code of the PDF libraries.</summary>
public enum PdfUse { Details, Text, Pages }

/// <summary>
/// A tiny PDF whose parts refer to each other in a circle, or are nested very deeply, makes the PDF libraries run out of
/// stack. That ends the process, and nothing can catch it. So a PDF is first read in a process of its own; when that one
/// ends, the file is refused and the app goes on.
/// </summary>
public static class PdfCheck
{
    /// <summary>The first argument of "ap" for <see cref="RunWorker"/>.</summary>
    public const string Command = "pdf-check";

    private const string Ready = "ready", Done = "done";

    /// <summary>Less than any thread of the app has, so a PDF that gets through here gets through there.</summary>
    private const int WorkerStack = 1024 * 1024;

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);
    private const int MaxKnown = 256;
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written, PdfUse Use), bool> Known = new();

    /// <summary>
    /// How to start the process that calls <see cref="RunWorker"/>; the arguments are added. The default is the ap.exe next to
    /// the app. Null, or a process that does not start, means that PDFs are read without the check.
    /// </summary>
    public static Func<ProcessStartInfo?> Worker { get; set; } = () =>
        Path.Combine(AppContext.BaseDirectory, "ap.exe") is var ap && File.Exists(ap) ? new ProcessStartInfo(ap) : null;

    /// <summary>Returns when the PDF can be read in the app. A file that is only damaged passes: reading it says what is wrong.</summary>
    /// <exception cref="ActionException">Reading it would end the app.</exception>
    public static void Demand(string path, PdfUse use)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        if (!file.Exists) return;
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc, use);
        if (Known.ContainsKey(key)) return;
        if (!Survives(file.FullName, null, use))
            throw new ActionException(Strings.Format("PdfEngine_Error_CouldnTReadIt", file.Name));
        if (Known.Count >= MaxKnown) Known.Clear();
        Known[key] = true;
    }

    /// <summary>The same for a PDF in memory.</summary>
    public static void Demand(byte[] pdf, PdfUse use)
    {
        if (!Survives("-", pdf, use)) throw new ActionException(Strings.Format("PdfEngine_Error_CouldnTReadIt", "PDF"));
    }

    private static bool Survives(string path, byte[]? data, PdfUse use)
    {
        if (Worker() is not { } start) return true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        foreach (var argument in new[] { Command, use.ToString(), path }) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return true; }

        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();   // a crash writes a lot there; left unread, it would block
        var input = Task.Run(() =>
        {
            try
            {
                using var stdin = process.StandardInput.BaseStream;
                if (data is not null) stdin.Write(data);
            }
            catch (IOException) { /* it has ended already */ }
        });

        var ended = process.WaitForExit(Limit);
        if (!ended)
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it has just ended */ }
        }

        Task.WaitAll(input, output, errors);   // its ends of the pipes are closed now
        if (!ended) return false;
        var said = output.Result;
        // A process that did not even get as far as "ready" says nothing about the file.
        return !said.Contains(Ready, StringComparison.Ordinal) || said.Contains(Done, StringComparison.Ordinal);
    }

    /// <summary>
    /// The other side, in the process that may end. Reads the PDF the way the app will, writes nothing to the disk, and says
    /// "ready" before and "done" after, also when the PDF is damaged.
    /// </summary>
    public static int RunWorker(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] == Command) args = [.. args.Skip(1)];
        if (args.Count != 2 || !Enum.TryParse<PdfUse>(args[0], out var use)) return 2;

        // No crash window and no crash report from Windows: ending here is expected.
        if (OperatingSystem.IsWindows()) SetErrorMode(0x0001 | 0x0002);
        Console.Out.WriteLine(Ready);
        Console.Out.Flush();
        var reader = new Thread(() =>
        {
            try { Read(args[1], use); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* the app gets the same error and explains it */ }
        }, WorkerStack);
        reader.Start();
        reader.Join();
        Console.Out.WriteLine(Done);
        return 0;
    }

    private static void Read(string path, PdfUse use)
    {
        byte[] pdf;
        if (path == "-")
        {
            using var all = new MemoryStream();
            using var stdin = Console.OpenStandardInput();
            stdin.CopyTo(all);
            pdf = all.ToArray();
        }
        else pdf = File.ReadAllBytes(path);

        if (use == PdfUse.Pages)
        {
            using var input = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
            using var output = new PdfSharp.Pdf.PdfDocument();
            foreach (var page in input.Pages) output.AddPage(page);
            output.Save(new MemoryStream(), closeStream: false);
            return;
        }

        using var document = PigDocument.Open(pdf);
        _ = document.Information.Title;
        if (use == PdfUse.Details)
        {
            if (document.NumberOfPages > 0) _ = document.GetPage(1).Width;
            return;
        }

        for (var n = 1; n <= document.NumberOfPages; n++) _ = ContentOrderTextExtractor.GetText(document.GetPage(n));
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
