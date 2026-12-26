using System.Diagnostics;
using System.Text;
using AutomationPortal.Core;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>PDFs that end the process that reads them. Without the check these tests end the test run instead of failing.</summary>
[Collection("pdf check")]
public sealed class PdfCheckTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pdf-check-").FullName;
    private readonly Func<ProcessStartInfo?> _before = PdfCheck.Worker;
    private readonly TimeSpan _limit = PdfCheck.Limit;
    private int _started;
    private bool _hangs, _noise;

    public PdfCheckTests() => PdfCheck.Worker = () =>
    {
        Interlocked.Increment(ref _started);
        var start = Host();
        if (_hangs) start.Environment["PDF_CHECK_HANGS"] = "1";
        if (_noise) start.Environment["PDF_CHECK_NOISE"] = "1";
        return start;
    };

    private static ProcessStartInfo Host()
    {
        var start = new ProcessStartInfo("dotnet");
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "PdfCheckHost.dll"));
        return start;
    }

    public void Dispose()
    {
        PdfCheck.Worker = _before;
        PdfCheck.Limit = _limit;
        PdfCheck.Log = null;
        Directory.Delete(_folder, recursive: true);
    }

    private static string Form(string other) =>
        $"<< /Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /A {other} 0 R >> >> /Length 5 >>\nstream\n/A Do\nendstream";

    private static readonly string[] FormsInACircle = [Form("6"), Form("5")];
    private static readonly string[] DeepArray = [new string('[', 100_000) + new string(']', 100_000)];

    private static byte[] Pdf(string content, params string[] more)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /XObject << /A 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            .. more,
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var starts = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            starts.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var table = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var start in starts) pdf.Append($"{start:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private string Save(string name, byte[] pdf)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, pdf);
        return path;
    }

    private string Good(string name)
    {
        using var doc = new PdfSharp.Pdf.PdfDocument();
        doc.AddPage();
        doc.AddPage();
        using var bytes = new MemoryStream();
        doc.Save(bytes, closeStream: false);
        return Save(name, bytes.ToArray());
    }

    [Fact]
    public void Forms_in_a_circle_are_refused_and_the_app_goes_on()
    {
        var pdf = Pdf("/A Do", FormsInACircle);
        Assert.True(pdf.Length < 2048);
        var path = Save("circle.pdf", pdf);

        Assert.Contains("circle.pdf", Assert.Throws<ActionException>(() => PdfEngine.GetInfo(path)).Message);
        Assert.Contains("circle.pdf", Assert.Throws<ActionException>(() => PdfEngine.GetText(path, null)).Message);
        Assert.Contains("circle.pdf", Assert.Throws<ActionException>(() => PdfEngine.GetText(path, "1")).Message);
        Assert.Contains("circle.pdf", Assert.Throws<ActionException>(() => DocumentText.Read(path)).Message);
        Assert.Throws<ActionException>(() => OpenAiProvider.PdfToText(pdf));
        Assert.Equal(pdf, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_deeply_nested_pdf_is_refused_by_merge_and_split_and_nothing_is_written()
    {
        var path = Save("deep.pdf", Pdf("q Q", DeepArray));
        var result = Path.Combine(_folder, "out.pdf");

        Assert.Throws<ActionException>(() => PdfEngine.PageCount(path));
        Assert.Throws<ActionException>(() => PdfEngine.Merge([Good("good.pdf"), path], result));
        Assert.Throws<ActionException>(() => PdfEngine.ExtractPages(path, [1], result));
        Assert.False(File.Exists(result));
    }

    [Fact]
    public void Page_lists_in_a_circle_are_refused()
    {
        var text = Encoding.Latin1.GetString(Pdf("q Q", "<< >>")).Replace("/Kids [3 0 R]", "/Kids [2 0 R]");
        var path = Save("pages.pdf", Encoding.Latin1.GetBytes(text));
        Assert.Throws<ActionException>(() => PdfEngine.Merge([path], Path.Combine(_folder, "out.pdf")));
    }

    [Fact]
    public void A_good_pdf_is_read_as_before_and_checked_once_for_each_use()
    {
        var path = Good("good.pdf");
        Assert.Equal(2, PdfEngine.PageCount(path));
        Assert.Equal(2, PdfEngine.PageCount(path));
        Assert.Equal(1, _started);
        Assert.Equal(2, PdfEngine.GetInfo(path).Pages);
        Assert.Equal(2, _started);
        Assert.Equal("", OpenAiProvider.PdfToText(File.ReadAllBytes(path)).Trim());
        Assert.Equal(3, _started);
    }

    [Fact]
    public void A_file_that_changed_is_checked_again()
    {
        var path = Good("good.pdf");
        Assert.Equal(2, PdfEngine.GetInfo(path).Pages);
        File.WriteAllBytes(path, Pdf("/A Do", FormsInACircle));
        Assert.Throws<ActionException>(() => PdfEngine.GetInfo(path));
    }

    [Fact]
    public void A_damaged_file_passes_the_check_and_keeps_its_own_message()
    {
        var path = Save("damaged.pdf", Encoding.Latin1.GetBytes("this is not a PDF"));
        PdfCheck.Demand(path, PdfUse.Text);
        Assert.Throws<ActionException>(() => PdfEngine.GetInfo(path));
        Assert.Equal(2, _started);
    }

    [Fact]
    public void A_file_that_could_not_be_opened_is_not_taken_for_a_good_one()
    {
        var path = Save("circle.pdf", Pdf("/A Do", FormsInACircle));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Contains("Close any program", Assert.Throws<ActionException>(() => PdfEngine.GetInfo(path)).Message);
        Assert.Contains("damaged", Assert.Throws<ActionException>(() => PdfEngine.GetInfo(path)).Message);
        Assert.Equal(2, _started);
    }

    [Fact]
    public void A_check_that_ends_early_is_not_good_whatever_else_was_written()
    {
        _noise = true;
        Assert.Throws<ActionException>(() => PdfEngine.PageCount(Good("good.pdf")));
    }

    [Fact]
    public void A_check_that_takes_too_long_says_so_and_not_that_the_file_is_damaged()
    {
        _hangs = true;
        PdfCheck.Limit = TimeSpan.FromSeconds(1);
        var message = Assert.Throws<ActionException>(() => PdfEngine.PageCount(Good("good.pdf"))).Message;
        Assert.Contains("too large", message);
        Assert.DoesNotContain("damaged", message);
    }

    [Fact]
    public void Stopping_the_run_stops_the_check()
    {
        _hangs = true;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfEngine.GetText(Good("good.pdf"), null, stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => OpenAiProvider.PdfToText([1], stop.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), watch.Elapsed.ToString());
    }

    [Fact]
    public void The_check_ends_when_the_app_does()
    {
        // Both wait for a PDF that never comes; the first plays the app.
        using var app = Waiting(null);
        using var check = Waiting(app.Id);
        try
        {
            Assert.Equal("ready", check.StandardOutput.ReadLine());
            Assert.False(check.WaitForExit(500));
            app.Kill();
            Assert.True(check.WaitForExit(30_000));
        }
        finally
        {
            if (!app.HasExited) app.Kill();
            if (!check.HasExited) check.Kill();
        }

        static Process Waiting(int? app)
        {
            var start = Host();
            foreach (var argument in new[] { PdfCheck.Command, "Text", "-" }) start.ArgumentList.Add(argument);
            if (app is { } id) start.ArgumentList.Add(id.ToString());
            start.RedirectStandardInput = start.RedirectStandardOutput = true;
            return Process.Start(start)!;
        }
    }

    [Fact]
    public void Without_a_process_to_check_with_a_good_pdf_still_opens()
    {
        var path = Good("good.pdf");
        var log = new List<string>();
        PdfCheck.Log = log.Add;
        PdfCheck.Worker = () => null;
        Assert.Equal(2, PdfEngine.PageCount(path));
        PdfCheck.Worker = () => new ProcessStartInfo(Path.Combine(_folder, "missing.exe"));
        Assert.Equal(2, PdfEngine.GetInfo(path).Pages);
        Assert.Single(log);
    }

    [Fact]
    public void A_process_that_ends_before_it_starts_reading_refuses_nothing()
    {
        PdfCheck.Worker = () =>
        {
            var start = new ProcessStartInfo("dotnet");
            start.ArgumentList.Add(Path.Combine(_folder, "missing.dll"));
            return start;
        };
        var path = Good("good.pdf");
        Assert.Equal(2, PdfEngine.PageCount(path));

        // It was not checked, so it is not known as good either.
        PdfCheck.Worker = () => { _started++; return Host(); };
        Assert.Equal(2, PdfEngine.PageCount(path));
        Assert.Equal(1, _started);
    }
}

/// <summary>The way to start the check is one setting for the whole process, so nothing else runs meanwhile.</summary>
[CollectionDefinition("pdf check", DisableParallelization = true)]
public sealed class PdfCheckCollection;
