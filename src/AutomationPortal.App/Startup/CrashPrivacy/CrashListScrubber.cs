using System.Globalization;
using System.Text.RegularExpressions;
using Sentry;
using Sentry.Protocol;

namespace CrashPrivacy;

/// <summary>What one app adds to <see cref="CrashListScrubber"/>.</summary>
/// <param name="Filter">The app's texts and names, with the user and PC name as forbidden words.</param>
/// <param name="Sources">The fixed names the app reports a crash from; they are the only values of the <c>source</c> tag and the mechanism type.</param>
/// <param name="Release">App and version, made by the app itself: <c>studio-portal@1.0.14</c>, in lower case and without a <c>+hash</c>.
/// Nothing is read from the PC.</param>
/// <param name="Environment">One of <c>production</c>, <c>beta</c>, <c>test</c>, <c>development</c>, <c>debug</c>.</param>
internal sealed record CrashListRules(CrashTextFilter Filter, IReadOnlySet<string> Sources, string Release, string Environment)
{
    /// <summary>The app's own tags, each with a check of its value. Every other tag is removed.</summary>
    public IReadOnlyDictionary<string, Func<string, bool>> Tags { get; init; } = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal);

    /// <summary>The fixed file names an attachment of typed feedback may have (<c>window-screenshot.png</c>). Empty: no attachment goes.</summary>
    public IReadOnlySet<string> FeedbackAttachments { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The categories a breadcrumb may have. Empty: no breadcrumb goes.</summary>
    public IReadOnlySet<string> BreadcrumbCategories { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The values a breadcrumb may carry, each with a check.</summary>
    public IReadOnlyDictionary<string, Func<string, bool>> BreadcrumbData { get; init; } = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal);
}

/// <summary>
/// A crash report built up from what is allowed: exception type, HRESULT, stack, module and version, and a text only when it is on the
/// app's list as a whole (<see cref="CrashTextFilter"/>). Every exception of a chain goes through the same steps. The caller gives
/// nothing but its lists, so no app has to clear a field itself. A test puts a made-up name in every text field the library has, so a
/// field that a later version adds is found there.
/// <para>
/// <see cref="Configure"/> is the only way to start the library with this filter: some of what it sends never passes a callback.
/// These calls stay forbidden for the app, because nothing here can filter them: <c>SentrySdk.StartSession</c> (a session carries an ID
/// of the PC) and <c>SentrySdk.CaptureCheckIn</c>. An app starts no transaction or span either, puts none on a scope, and does not call
/// <c>SentrySdk.ContinueTrace</c>: such a name would go in the header of a report. As a safeguard no report goes while one is running.
/// </para>
/// </summary>
internal static partial class CrashListScrubber
{
    // Stands for "no address", so the server does not look up a place from the connection.
    private const string NoAddress = "0.0.0.0";

    private const string HResultKey = "HResult";

    private static readonly string[] KeptContexts = ["os", "runtime"];

    private static readonly string[] Environments = ["production", "beta", "test", "development", "debug"];

    // The words Windows and .NET use for themselves. Every other part of such a text is a number.
    private static readonly HashSet<string> SystemWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "NT", "Server", "Edition", "Version", "Build", "NET", "Core", "Framework", "win", "win10", "win11",
        "x64", "x86", "arm64", "alpha", "beta", "preview", "rc", "rtm", "servicing",
    };

    // The mechanism types the crash library writes itself.
    private static readonly string[] LibraryMechanisms = ["generic", "chained", "AppDomain.UnhandledException", "UnobservedTaskException"];

    /// <summary>
    /// The options of the crash library that decide what leaves the PC. Call it last, so that nothing the app set before it stays.
    /// The app sets its address, and what is not about privacy, itself. The cache folder is taken off: the library would send what an
    /// earlier version left there without any filter. So a report that can't be sent at once is lost.
    /// </summary>
    /// <param name="feedback">
    /// The app's own filter for typed feedback; none: no feedback goes. It decides about the message and the e-mail address the user gave.
    /// Everything else is cleaned here afterwards.
    /// </param>
    /// <exception cref="ArgumentException">Release or environment is not in the fixed form.</exception>
    internal static void Configure(SentryOptions options, CrashListRules rules, Func<SentryEvent, SentryHint, SentryEvent?>? feedback = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(rules);
        if (!ReleaseName().IsMatch(rules.Release) || !Environments.Contains(rules.Environment, StringComparer.Ordinal))
        {
            throw new ArgumentException("Release or environment is not in the fixed form.", nameof(rules));
        }

        // Set here, else the library takes them from the PC's environment variables.
        options.Release = rules.Release;
        options.Environment = rules.Environment;
        options.Distribution = null;
        options.ServerName = string.Empty;
        options.CacheDirectoryPath = null;
        options.Debug = false;
        options.SendDefaultPii = false;
        options.IsEnvironmentUser = false;
        options.ReportAssembliesMode = ReportAssembliesMode.None;

        // A session carries the library's ID of this PC, which can be the network adapter's address, and passes no callback.
        options.AutoSessionTracking = false;
        options.SendClientReports = false;
        options.EnableSpotlight = false;
        options.TracesSampler = null;
        options.TracesSampleRate = 0;
        options.EnableLogs = false;
        options.SetBeforeSend((evt, hint) => SentrySdk.GetSpan() is null ? BeforeSend(evt, hint, rules) : null);
        options.SetBeforeSendFeedback((evt, hint) => feedback is null ? null : BeforeFeedback(evt, hint, rules, feedback));
        options.SetBeforeBreadcrumb((crumb, _) => BeforeBreadcrumb(crumb, rules));
        options.SetBeforeSendTransaction(static (_, _) => null);
        options.SetBeforeSendLog(static _ => null);
        options.SetBeforeSendMetric(static _ => null);
    }

    /// <summary>
    /// Typed feedback: the app's filter does the message and the e-mail address, this cleans the rest: only the listed attachments and
    /// tags stay. When anything fails, it does not go.
    /// </summary>
    internal static SentryEvent? BeforeFeedback(SentryEvent evt, SentryHint hint, CrashListRules rules, Func<SentryEvent, SentryHint, SentryEvent?> filter)
    {
        try
        {
            if (filter(evt, hint) is not { } result)
            {
                return null;
            }

            ScrubCommon(result, rules, "feedback");
            if (result.Contexts.Feedback is { } feedback)
            {
                feedback.Name = null;
                feedback.Url = null;
            }

            result.Message = null;
            result.SentryExceptions = null;
            result.SentryThreads = null;
            foreach (var attachment in hint.Attachments.Where(a => !rules.FeedbackAttachments.Contains(a.FileName)).ToList())
            {
                hint.Attachments.Remove(attachment);
            }

            ((ICollection<Breadcrumb>)result.Breadcrumbs).Clear();
            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>For <c>SetBeforeSend</c>. No attachment goes. When anything fails, the report does not go.</summary>
    internal static SentryEvent? BeforeSend(SentryEvent evt, SentryHint? hint, CrashListRules rules)
    {
        try
        {
            hint?.Attachments.Clear();
            Scrub(evt, rules);
            return evt;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>For <c>SetBeforeBreadcrumb</c>. A breadcrumb goes as it was, or not at all.</summary>
    internal static Breadcrumb? BeforeBreadcrumb(Breadcrumb? crumb, CrashListRules rules)
    {
        try
        {
            return crumb is not null && IsAllowed(crumb, rules) ? crumb : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static void Scrub(SentryEvent evt, CrashListRules rules)
    {
        var filter = rules.Filter;
        ScrubCommon(evt, rules);

        if (evt.Message is { } message)
        {
            message.Message = filter.Filter(message.Message);
            message.Formatted = filter.Filter(message.Formatted);
            message.Params = null;
        }

        // Kept as lists: a lazy sequence would make new, uncleaned items when the report is written.
        var exceptions = evt.SentryExceptions?.ToList();
        evt.SentryExceptions = exceptions;
        foreach (var exception in exceptions ?? [])
        {
            Scrub(exception, rules);
        }

        var threads = evt.SentryThreads?.ToList();
        evt.SentryThreads = threads;
        foreach (var thread in threads ?? [])
        {
            thread.Name = null;
            ScrubFrames(thread.Stacktrace, filter);
        }

        // Breadcrumbs have no public way out but their own collection. When that is not there, this throws and the report is dropped.
        var crumbs = (ICollection<Breadcrumb>)evt.Breadcrumbs;
        var kept = crumbs.Where(c => IsAllowed(c, rules)).ToList();
        crumbs.Clear();
        foreach (var crumb in kept)
        {
            crumbs.Add(crumb);
        }
    }

    // What a crash report and feedback have in common: who, where and which version.
    private static void ScrubCommon(SentryEvent evt, CrashListRules rules, string keptContext = "")
    {
        var filter = rules.Filter;
        evt.ServerName = null;
        evt.User = new SentryUser { IpAddress = NoAddress };
        evt.Request = new SentryRequest();
        evt.TransactionName = null;
        evt.Logger = null;
        evt.Release = rules.Release;
        evt.Environment = rules.Environment;
        evt.Distribution = null;
        evt.Platform = "csharp";
        evt.SetFingerprint([]);
        evt.Modules.Clear();
        evt.DebugImages?.Clear();
        evt.Sdk.Name = evt.Sdk.Name is { } name && LibraryName().IsMatch(name) ? name : null;
        evt.Sdk.Version = evt.Sdk.Version is { } version && IsSystemText(version) ? version : null;
        if (evt.Sdk.Packages.Any(static p => !PackageName().IsMatch(p.Name) || !IsSystemText(p.Version)))
        {
            // There is no public way to take a package out again.
            throw new InvalidOperationException("Unknown package in the report.");
        }

        foreach (var key in evt.Contexts.Keys.ToList())
        {
            if (!KeptContexts.Contains(key, StringComparer.Ordinal) && key != keptContext)
            {
                evt.Contexts.Remove(key);
            }
        }

        if (evt.Contexts.ContainsKey("os"))
        {
            var os = evt.Contexts.OperatingSystem;
            os.Name = SystemText(os.Name);
            os.Version = SystemText(os.Version);
            os.Build = SystemText(os.Build);
            os.RawDescription = SystemText(os.RawDescription);
            os.KernelVersion = SystemText(os.KernelVersion);
        }

        if (evt.Contexts.ContainsKey("runtime"))
        {
            var runtime = evt.Contexts.Runtime;
            runtime.Name = SystemText(runtime.Name);
            runtime.Version = SystemText(runtime.Version);
            runtime.Build = SystemText(runtime.Build);
            runtime.RawDescription = SystemText(runtime.RawDescription);
            runtime.Identifier = SystemText(runtime.Identifier);
        }

        ((IDictionary<string, object?>)evt.Extra).Clear();
        foreach (var (key, value) in evt.Tags.ToList())
        {
            var allowed = key == "source" ? rules.Sources.Contains(value) : rules.Tags.TryGetValue(key, out var check) && check(value) && filter.HasNoNames(value);
            if (!allowed)
            {
                evt.UnsetTag(key);
            }
        }
    }

    private static void Scrub(SentryException exception, CrashListRules rules)
    {
        var filter = rules.Filter;
        if (!filter.IsKnownTypeName(exception.Type) || !filter.HasNoNames(exception.Type))
        {
            exception.Type = "Exception";
        }

        // The HRESULT is read before the mechanism's data is cleared.
        var hresult = exception.Mechanism is { } m && m.Data.TryGetValue(HResultKey, out var raw) ? HResult(raw) : null;
        exception.Value = filter.FilterMessage(exception.Type, hresult, exception.Value);
        exception.Module = Assembly(exception.Module, filter);
        ScrubFrames(exception.Stacktrace, filter);
        if (exception.Mechanism is not { } mechanism)
        {
            return;
        }

        if (!rules.Sources.Contains(mechanism.Type) && !LibraryMechanisms.Contains(mechanism.Type, StringComparer.Ordinal))
        {
            mechanism.Type = "generic";
        }

        // Exception.HelpLink and everything in Exception.Data arrive here as they were.
        mechanism.HelpLink = null;
        mechanism.Description = null;
        mechanism.Source = mechanism.Source is { } source && ChainPlace().IsMatch(source) ? source : null;
        mechanism.Meta.Clear();
        mechanism.Data.Clear();
        if (hresult is { } code)
        {
            mechanism.Data[HResultKey] = "0x" + code.ToString("X8", CultureInfo.InvariantCulture);
        }
    }

    private static void ScrubFrames(SentryStackTrace? stack, CrashTextFilter filter)
    {
        foreach (var frame in stack?.Frames ?? [])
        {
            // The assembly says whose code a frame is. A frame of any other assembly, or of none, stays as an empty place in the stack.
            var package = Assembly(frame.Package, filter);
            var known = package is not null;
            frame.Package = package;
            frame.Function = known && filter.FrameFunction(frame.Function) is { } function && filter.HasNoNames(function) ? function : null;
            frame.Module = known && filter.IsKnownTypeName(frame.Module) && filter.HasNoNames(frame.Module) ? frame.Module : null;
            frame.FileName = known ? SourceFile(frame.FileName, filter) : null;
            frame.AbsolutePath = known ? SourceFile(frame.AbsolutePath, filter) : null;
            frame.Platform = null;
            frame.AddressMode = frame.AddressMode is { } mode && AddressPlace().IsMatch(mode) ? mode : null;
            frame.ContextLine = null;
            frame.PreContext.Clear();
            frame.PostContext.Clear();
            frame.Vars.Clear();
        }
    }

    private static bool IsAllowed(Breadcrumb crumb, CrashListRules rules) =>
        crumb.Category is { } category && rules.BreadcrumbCategories.Contains(category)
        && crumb.Type is null or "" or "default"
        && rules.Filter.IsAllowed(crumb.Message)
        && (crumb.Data is null || crumb.Data.All(p => rules.BreadcrumbData.TryGetValue(p.Key, out var check) && check(p.Value) && rules.Filter.HasNoNames(p.Value)));

    private static string? Assembly(string? name, CrashTextFilter filter) =>
        filter.HasNoNames(name) && (filter.IsKnownAssembly(name) || filter.IsModuleName(name)) ? name : null;

    // "C:\build\src\App\Views\Shell.cs" becomes "Shell.cs".
    private static string? SourceFile(string? path, CrashTextFilter filter)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        return SourceFileName().IsMatch(name) && filter.HasNoNames(name) ? name : null;
    }

    // What Windows and .NET say about themselves: their own words, numbers and separators, nothing else.
    private static string? SystemText(string? text) => IsSystemText(text) ? text : null;

    private static bool IsSystemText(string? text) =>
        text is { Length: > 0 and <= 100 } && SystemShape().IsMatch(text)
        && text.Split([' ', '.', '-', '(', ')'], StringSplitOptions.RemoveEmptyEntries).All(static part => part.All(char.IsAsciiDigit) ? part.Length <= 6 : SystemWords.Contains(part));

    private static int? HResult(object? value) =>
        value?.ToString() is { } text && HexNumber().IsMatch(text)
            ? unchecked((int)uint.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))
            : null;

    [GeneratedRegex(@"^0[xX][0-9A-Fa-f]{1,8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HexNumber();

    [GeneratedRegex(@"^InnerException(?:s\[[0-9]{1,3}\])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChainPlace();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]{0,99}\.(?:cs|xaml)\z", RegexOptions.CultureInvariant)]
    private static partial Regex SourceFileName();

    [GeneratedRegex(@"^[A-Za-z0-9 .()\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SystemShape();

    // "studio-portal@1.0.14", "studio-portal@1.0.14-beta2" or "1.0.14".
    [GeneratedRegex(@"^(?:[a-z][a-z0-9.\-]{0,39}@)?[0-9]{1,5}(?:\.[0-9]{1,5}){1,3}(?:-[a-z]{1,8}\.?[0-9]{0,4})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseName();

    [GeneratedRegex(@"^sentry\.dotnet(?:\.[a-z]{1,20})*\z", RegexOptions.CultureInvariant)]
    private static partial Regex LibraryName();

    [GeneratedRegex(@"^nuget:[sS]entry(?:\.[a-zA-Z]{1,20})*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^(?:abs|rel:[0-9]{1,5})\z", RegexOptions.CultureInvariant)]
    private static partial Regex AddressPlace();
}
