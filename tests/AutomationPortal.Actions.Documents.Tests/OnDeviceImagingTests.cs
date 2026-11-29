using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

[Collection("on-device-imaging")]
public class OnDeviceImagingTests
{
    private sealed class Fake : IOnDeviceImaging
    {
        public OnDeviceImagingState State = OnDeviceImagingState.Ready;
        public string? EnsureResult;
        public int EnsureCalls, CutCalls;
        public Task<OnDeviceImagingState> GetStateAsync(CancellationToken ct) => Task.FromResult(State);
        public Task<string?> EnsureReadyAsync(CancellationToken ct) { EnsureCalls++; return Task.FromResult(EnsureResult); }
        public Task<CutOutPicture?> RemoveBackgroundAsync(byte[] image, CancellationToken ct) { CutCalls++; return Task.FromResult<CutOutPicture?>(new CutOutPicture(new byte[] { 1, 2, 3 }, 4, 5)); }
        public Task<string?> RecognizeTextAsync(byte[] image, CancellationToken ct) => Task.FromResult<string?>("HELLO");
    }

    private static async Task<T> With<T>(Fake? fake, Func<Task<T>> body)
    {
        var old = OnDeviceImaging.Provider;
        OnDeviceImaging.Provider = fake;
        try { return await body(); } finally { OnDeviceImaging.Provider = old; }
    }

    [Theory]
    [InlineData(OnDeviceImagingState.NotSupported)]
    [InlineData(OnDeviceImagingState.Unavailable)]
    public async Task Unsupported_pc_says_it_needs_a_Copilot_PC_and_does_nothing(OnDeviceImagingState state)
    {
        using var d = new TempDir(); using var host = T.Host();
        var src = await T.MakeImage(d.File("a.png"), 40, 20);
        var fake = new Fake { State = state };
        var ex = await Assert.ThrowsAsync<ActionException>(() => With(fake, () => T.Run(host, new RemoveBackgroundAction(), ContentValue.Images(new[] { src }))));
        Assert.Equal("Needs a Copilot+ PC", ex.Message);
        Assert.Equal(0, fake.CutCalls);
        Assert.Single(Directory.GetFiles(d.Path));
    }

    [Fact]
    public async Task No_provider_means_not_available()
    {
        Assert.Equal("Needs a Copilot+ PC", await With<string?>(null, () => OnDeviceImaging.UnavailableReasonAsync(default)));
    }

    [Fact]
    public async Task Not_ready_asks_Windows_to_set_up_and_reports_a_failure()
    {
        var fake = new Fake { State = OnDeviceImagingState.NotReady, EnsureResult = "No space" };
        Assert.Equal("No space", await OnDeviceImaging.UnavailableReasonAsync(default, fake));
        Assert.Equal(1, fake.EnsureCalls);
        fake.EnsureResult = null;
        Assert.Null(await OnDeviceImaging.UnavailableReasonAsync(default, fake));
    }

    [Fact]
    public async Task Cut_out_is_a_new_png_and_the_original_is_untouched_and_never_overwritten()
    {
        using var d = new TempDir(); using var host = T.Host();
        var src = await T.MakeImage(d.File("a.png"), 40, 20);
        var before = File.ReadAllBytes(src);
        File.WriteAllText(d.File("a-cutout.png"), "keep me");

        var r = await With(new Fake(), () => T.Run(host, new RemoveBackgroundAction(), ContentValue.Images(new[] { src })));

        var img = Assert.IsType<ImageItem>(r[0]);
        Assert.Equal("a-cutout (2).png", Path.GetFileName(img.Path));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(img.Path));
        Assert.Equal("keep me", File.ReadAllText(d.File("a-cutout.png")));
        Assert.Equal(before, File.ReadAllBytes(src));
    }

    [Fact]
    public async Task Read_text_returns_the_recognised_text()
    {
        using var d = new TempDir(); using var host = T.Host();
        var src = await T.MakeImage(d.File("a.png"), 40, 20);
        var r = await With(new Fake(), () => T.Run(host, new ReadTextInImageAction(), ContentValue.Images(new[] { src })));
        Assert.Equal("HELLO", r.AsText());
    }
}
