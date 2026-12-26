using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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

    private const string Ready = "ready", Done = "done", InUse = "in use", Denied = "denied", TooLarge = "too large";

    private enum Result { Good, Unchecked, Ends, InUse, Denied, TooLarge }

    /// <summary>Less than any thread of the app has, so a PDF that gets through here gets through there.</summary>
    private const int WorkerStack = 1024 * 1024;

    internal static TimeSpan Limit { get; set; } = TimeSpan.FromMinutes(10);
    private const int MaxKnown = 256;
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written, PdfUse Use), bool> Known = new();

    /// <summary>
    /// How to start the process that calls <see cref="RunWorker"/>; the arguments are added. The default is the ap.exe next to
    /// the app. Null, or a process that does not start, means that PDFs are read without the check.
    /// </summary>
    public static Func<ProcessStartInfo?> Worker { get; set; } = () =>
        Path.Combine(AppContext.BaseDirectory, "ap.exe") is var ap && File.Exists(ap) ? new ProcessStartInfo(ap) : null;

    /// <summary>Gets one line, once, when PDFs are read without the check. For the log only: the user can't do anything with it.</summary>
    public static Action<string>? Log { get; set; }

    private static int _logged;

    private static Result Unchecked(string why)
    {
        if (Log is { } log && Interlocked.Exchange(ref _logged, 1) == 0) log("PDFs are read without a check first: " + why);
        return Result.Unchecked;
    }

    /// <summary>Returns when the PDF can be read in the app. A file that is only damaged passes: reading it says what is wrong.</summary>
    /// <exception cref="ActionException">Reading it would end the app, or it could not be checked: nothing is known about it then.</exception>
    public static void Demand(string path, PdfUse use, CancellationToken ct = default)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        if (!file.Exists) return;
        var key = (file.FullName, file.Length, file.LastWriteTimeUtc, use);
        if (Known.ContainsKey(key)) return;
        var result = Check(file.FullName, null, use, ct);
        Refuse(result, file.Name);
        if (result != Result.Good) return;
        if (Known.Count >= MaxKnown) Known.Clear();
        Known[key] = true;
    }

    /// <summary>The same for a PDF in memory.</summary>
    public static void Demand(byte[] pdf, PdfUse use, CancellationToken ct = default) => Refuse(Check("-", pdf, use, ct), "PDF");

    private static void Refuse(Result result, string name)
    {
        var text = result switch
        {
            Result.Good or Result.Unchecked => null,
            Result.InUse => "DocumentText_Error_CouldnTOpenClose",
            Result.Denied => "DocumentText_Error_AutomationPortalIsnT",
            Result.TooLarge => "PdfCheck_Error_TooLarge",
            _ => "PdfEngine_Error_CouldnTReadIt",
        };
        if (text is not null) throw new ActionException(Strings.Format(text, name));
    }

    private static Result Check(string path, byte[]? data, PdfUse use, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Worker() is not { } start) return Unchecked("ap.exe is not next to the app.");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        foreach (var argument in new[] { Command, use.ToString(), path, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) }) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return Unchecked(ex.Message); }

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

        bool ended;
        using (ct.Register(Kill))
        {
            ended = process.WaitForExit(Limit);
            if (!ended) Kill();
            Task.WaitAll(input, output, errors);   // its ends of the pipes are closed now
        }
        ct.ThrowIfCancellationRequested();
        if (!ended) return Result.TooLarge;
        var said = output.Result.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return said switch
        {
            [.., Done] => Result.Good,
            [.., InUse] => Result.InUse,
            [.., Denied] => Result.Denied,
            [.., TooLarge] => Result.TooLarge,
            _ when said.Contains(Ready) => Result.Ends,
            // A process that did not even get as far as "ready" says nothing about the file.
            _ => Unchecked("the check ended before it began."),
        };

        void Kill()
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it has just ended */ }
        }
    }

    /// <summary>
    /// The other side, in the process that may end. Reads the PDF the way the app will, writes nothing to the disk, and says
    /// "ready" before and "done" after, also when the PDF is damaged. When the file could not be opened it says that instead: then
    /// nothing is known about it. It ends by itself when the app does.
    /// </summary>
    public static int RunWorker(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] == Command) args = [.. args.Skip(1)];
        if (args.Count is not (2 or 3) || !Enum.TryParse<PdfUse>(args[0], out var use)) return 2;

        // No crash window and no crash report from Windows: ending here is expected.
        if (OperatingSystem.IsWindows()) SetErrorMode(0x0001 | 0x0002);
        Console.Out.WriteLine(Ready);
        Console.Out.Flush();
        if (args.Count == 3 && int.TryParse(args[2], CultureInfo.InvariantCulture, out var app)) EndWith(app);
        var says = Done;
        var reader = new Thread(() =>
        {
            byte[] pdf;
            try { pdf = Load(args[1]); }
            catch (IOException) { says = InUse; return; }
            catch (UnauthorizedAccessException) { says = Denied; return; }
            catch (OutOfMemoryException) { says = TooLarge; return; }
            try { Read(pdf, use); }
            catch (OutOfMemoryException) { says = TooLarge; }
            catch (Exception) { /* the app gets the same error and explains it */ }
        }, WorkerStack) { IsBackground = true };
        reader.Start();
        reader.Join();
        Console.Out.WriteLine(says);
        return 0;
    }

    /// <summary>Without this, a file that takes for ever would keep this process going after the app is closed.</summary>
    private static void EndWith(int app) => new Thread(() =>
    {
        try
        {
            using var process = Process.GetProcessById(app);
            process.WaitForExit();
        }
        catch (ArgumentException) { /* it has ended already */ }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        Environment.Exit(3);
    }) { IsBackground = true }.Start();

    private static byte[] Load(string path)
    {
        if (path == "-")
        {
            using var all = new MemoryStream();
            using var stdin = Console.OpenStandardInput();
            stdin.CopyTo(all);
            return all.ToArray();
        }
        if (new FileInfo(path) is { Exists: true } file && file.Length > Array.MaxLength) throw new OutOfMemoryException();   // more than one array holds
        return File.ReadAllBytes(path);
    }

    private static void Read(byte[] pdf, PdfUse use)
    {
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
