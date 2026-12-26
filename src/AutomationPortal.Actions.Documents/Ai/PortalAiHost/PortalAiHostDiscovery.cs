using System.Net;
using System.Text;
using System.Text.Json;

namespace AutomationPortal.Actions.Documents;

public sealed record PortalAiHostEndpoint(string BaseUrl, string? InstanceId, string? HostVersion, Portal.AiHostGuard.AiHostTrust? Kind = null);

public sealed record PortalAiHostReply(int Status, string Body)
{
    public bool Ok => Status is >= 200 and < 300;

    /// <summary>The kind of host that answered (Store or portable); null when that wasn't checked.</summary>
    internal Portal.AiHostGuard.AiHostTrust? From { get; init; }

    /// <summary>The <c>error.code</c> of an error answer, or null.</summary>
    public string? ErrorCode => ErrorField("code");

    public string? ErrorField(string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(Body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e)
                && e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var c) && c.ValueKind == JsonValueKind.String) return c.GetString();
        }
        catch (JsonException) { }
        return null;
    }
}

internal static class PortalAiHostApi
{
    public static readonly Lazy<HttpClient> SharedHttp = new(() =>
        new HttpClient(PortalAiHostGuardHandler.CreateDefault(checkOwner: !PortalAiHostIdentity.DebugOverrideActive)) { Timeout = Timeout.InfiniteTimeSpan });

    public const string ClientAppHeader = "X-Portal-Client-App";
    public const string ClientAppName = "Automation Portal";

    /// <summary>Wraps a client so every request it sends carries the optional client-app header.</summary>
    public static HttpClient WithClientHeader(HttpClient inner) =>
        new(new ClientHeaderHandler(inner)) { Timeout = Timeout.InfiniteTimeSpan };

    private sealed class ClientHeaderHandler(HttpClient inner) : HttpMessageHandler
    {
        // A message can only be sent once, so the copy goes to the wrapped client.
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
            foreach (var h in request.Headers) copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
            copy.Headers.Remove(ClientAppHeader);
            copy.Headers.TryAddWithoutValidation(ClientAppHeader, ClientAppName);
            if (request.Content is { } content)
            {
                var bytes = await content.ReadAsByteArrayAsync(ct);
                copy.Content = new ByteArrayContent(bytes);
                foreach (var h in content.Headers) copy.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            return await inner.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, ct);
        }
    }

    public static async Task<PortalAiHostReply> SendAsync(HttpClient http, HttpMethod method, string url, string? token, string? json,
        TimeSpan timeout, CancellationToken ct, string? priority = null, Portal.AiHostGuard.AiHostTrust? onlyKind = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(ClientAppHeader, ClientAppName);
        if (onlyKind is { } only) request.Options.Set(ConnectionsByHostKind.OnlyKind, only);
        if (priority is not null) request.Headers.TryAddWithoutValidation("X-Portal-Priority", priority);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.SendAsync(request, cts.Token);
            if ((int)response.StatusCode is >= 300 and < 400) throw new HttpRequestException("Portal AI Host answered with a redirect, which is never followed.");
            // The answer is read through a ceiling, so a wrong program on the port can't make the app swallow gigabytes.
            await using var raw = new PortalAiHostGuardHandler.CappedStream(await response.Content.ReadAsStreamAsync(cts.Token), PortalAiHostGuardHandler.DefaultMaxResponseBytes);
            using var reader = new StreamReader(raw, Encoding.UTF8);
            return new PortalAiHostReply((int)response.StatusCode, await reader.ReadToEndAsync(cts.Token))
            {
                From = request.Options.TryGetValue(ConnectionsByHostKind.Kind, out var kind) ? kind : null,
            };
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException(Strings.Get("PortalAiHostApi_Error_PortalAIHostDidn"), ex);   // the cause tells a slow host from one that isn't there
        }
    }
}

/// <summary>
/// Finds a running Portal AI Host: the development override, then the discovery file in the host's package folder,
/// then the default port. Every candidate is checked with <c>GET /host/ping</c>. Read-only.
/// </summary>
public sealed class PortalAiHostDiscovery
{
    private readonly HttpClient _http;
    private readonly Func<string, string?> _env;
    private readonly string? _localAppData;
    private readonly Func<Task<bool>> _installedProbe;
    private readonly Func<string, Task<bool>> _listening;

    public PortalAiHostDiscovery(HttpClient? http = null, Func<string, string?>? env = null, string? localAppData = null, Func<Task<bool>>? installedProbe = null,
        Func<string, Task<bool>>? listening = null)
    {
        _listening = listening ?? IsListeningAsync;
        _http = http ?? PortalAiHostApi.SharedHttp.Value;
        _env = env ?? Environment.GetEnvironmentVariable;
        _localAppData = localAppData ?? UserFolders.LocalAppData();
        _installedProbe = installedProbe ?? DefaultInstalledProbe;
    }

    internal HttpClient Http => _http;

    /// <summary>After <see cref="DiscoverAsync"/> found nothing: true when something does listen at the host's address but didn't answer in time.</summary>
    public bool FoundSilentHost { get; private set; }

    public async Task<PortalAiHostEndpoint?> DiscoverAsync(CancellationToken ct = default, Portal.AiHostGuard.AiHostTrust? preferredKind = null)
    {
        FoundSilentHost = false;
        if (PortalAiHostIdentity.EnvironmentOverride(_env) is { } over && NormalizeLoopback(over) is { } overUrl
            && await PingAsync(overUrl, null, ct) is { } viaEnv)
            return viaEnv;

        PortalAiHostEndpoint? otherKind = null;
        foreach (var file in DiscoveryFiles())
        {
            if (ReadDiscoveryFile(file) is not { } info || NormalizeLoopback(info.BaseUrl) is not { } url) continue;
            if (await PingAsync(url, info.InstanceId, ct) is not { } viaFile) continue;
            if (preferredKind is null || viaFile.Kind == preferredKind) return viaFile;
            otherKind ??= viaFile;
        }

        // A test data root only trusts the env override and its own copy of the discovery file.
        if (UserFolders.IsSandboxed) return otherKind;

        var defaultUrl = $"http://127.0.0.1:{PortalAiHostConstants.DefaultPort}";
        if (otherKind?.BaseUrl != defaultUrl && await PingAsync(defaultUrl, null, ct) is { } viaDefault
            && (preferredKind is null || otherKind is null || viaDefault.Kind == preferredKind))
            return viaDefault;

        return otherKind;
    }

    public Task<bool> IsInstalledAsync() => _installedProbe();

    private async Task<bool> DefaultInstalledProbe()
    {
        if (DiscoveryFiles().Any()) return true;
        if (UserFolders.IsSandboxed) return false;
        try
        {
            var support = await Windows.System.Launcher.QueryUriSupportAsync(new Uri(PortalAiHostConstants.StartUri), Windows.System.LaunchQuerySupportType.Uri);
            return support == Windows.System.LaunchQuerySupportStatus.Available;
        }
        catch (Exception) { return false; }
    }

    private IEnumerable<string> DiscoveryFiles()
    {
        var packages = Path.Combine(_localAppData ?? "", "Packages");
        foreach (var pfn in PortalAiHostConstants.PackageFamilyNames)
        {
            var file = DiscoveryPath(Path.Combine(packages, pfn));
            if (File.Exists(file)) yield return file;
        }
    }

    private static string DiscoveryPath(string packageDir) => Path.Combine(packageDir, "LocalState", "discovery", "host.json");

    internal static PortalAiHostEndpoint? ReadDiscoveryFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            return ParseDiscovery(doc.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static PortalAiHostEndpoint? ParseDiscovery(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (Str(root, "service") is { } service && !service.Equals(PortalAiHostConstants.ServiceName, StringComparison.Ordinal)) return null;
        var url = Str(root, "base_url");
        if (url is null && root.TryGetProperty("port", out var port) && port.TryGetInt32(out var p)) url = $"http://127.0.0.1:{p}";
        return url is null ? null : new PortalAiHostEndpoint(url, Str(root, "instance_id"), Str(root, "host_version"));
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Only plain http to 127.0.0.1 is ever used (no names, no other addresses, no login in the address), so the access token can't be sent anywhere else.</summary>
    internal static string? NormalizeLoopback(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo) || uri.Host != "127.0.0.1" || uri.Port is < 1 or > 65535) return null;
        return $"http://127.0.0.1:{uri.Port}";
    }

    private async Task<PortalAiHostEndpoint?> PingAsync(string baseUrl, string? expectedInstance, CancellationToken ct)
    {
        try
        {
            var reply = await PortalAiHostApi.SendAsync(_http, HttpMethod.Get, baseUrl + "/host/ping", null, null, TimeSpan.FromSeconds(2), ct);
            if (!reply.Ok) return null;
            using var doc = JsonDocument.Parse(reply.Body);
            var root = doc.RootElement;
            if (Str(root, "service") != PortalAiHostConstants.ServiceName) return null;
            var instance = Str(root, "instance_id");
            if (expectedInstance is not null && !string.Equals(expectedInstance, instance, StringComparison.Ordinal)) return null;
            return new PortalAiHostEndpoint(baseUrl, instance, Str(root, "host_version"), reply.From);
        }
        catch (HttpRequestException ex) when (ex.InnerException is OperationCanceledException)
        {
            // Windows can take this long just to refuse a connection, so a timeout alone doesn't show that anything is there.
            if (await _listening(baseUrl)) FoundSilentHost = true;
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException) { return null; }
    }

    private static async Task<bool> IsListeningAsync(string baseUrl)
    {
        try
        {
            var uri = new Uri(baseUrl);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or UriFormatException) { return false; }
    }
}
