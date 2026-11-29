namespace AutomationPortal.Actions.Documents;

public sealed class RemoveBackgroundAction : ShortcutAction
{
    private static readonly ActionDescriptor D = new()
    {
        Id = "img.removeBackground", Title = Strings.Get("RemoveBackgroundAction_Title"), Category = ActionCategories.Images, Icon = "ImageEdit24",
        Keywords = new[] { "cut out", "cutout", "transparent", "subject", "background", "sticker", "copilot+" },
        Summary = Strings.Get("RemoveBackgroundAction_Summary"),
        Description = Strings.Get("RemoveBackgroundAction_Description"),
        InputKinds = new[] { ContentKind.Image }, OutputKind = ContentKind.Image, OutputName = Strings.Get("RemoveBackgroundAction_OutputName"),
        Parameters = new[] { ImageParams.Images(), ImageParams.Suffix("-cutout") }.Concat(ImageParams.SaveParams()).ToArray(),
    };
    public override ActionDescriptor Descriptor => D;

    public override async Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var images = await ctx.GetImagesAsync("images");
        if (images.Count == 0) throw new ActionException(Strings.Get("CompressMediaAction_Error_ThereAreNoPictures"));
        var suffix = await ctx.GetTextAsync("suffix", "-cutout");
        if (await OnDeviceImaging.UnavailableReasonAsync(ctx.CancellationToken) is { } why) throw new ActionException(why);
        var imaging = OnDeviceImaging.Provider!;
        var target = await OutputTarget.ReadAsync(ctx);
        var results = new List<ImageItem>();
        foreach (var img in images)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            var bytes = await File.ReadAllBytesAsync(img.Path, ctx.CancellationToken);   // the original is only read
            var cut = await imaging.RemoveBackgroundAsync(bytes, ctx.CancellationToken)
                ?? throw new ActionException(Strings.Format("RemoveBackgroundAction_Error_NoSubject", Path.GetFileName(img.Path)));
            var dst = target.NewPath(img.Path, Path.GetFileNameWithoutExtension(img.Path) + suffix + ".png");
            var written = await NewFile.WriteAsync(dst, s => s.WriteAsync(cut.Png, 0, cut.Png.Length, ctx.CancellationToken));
            target.Record(written);
            ctx.ReportProgress($"Saved {Path.GetFileName(written)}");
            results.Add(new ImageItem(written, cut.Width, cut.Height));
            ctx.ReportCount(results.Count, images.Count);
        }
        return ContentValue.FromItems(results);
    }
}

public sealed class ReadTextInImageAction : ShortcutAction
{
    private static readonly ActionDescriptor D = new()
    {
        Id = "img.readText", Title = Strings.Get("ReadTextInImageAction_Title"), Category = ActionCategories.Images, Icon = "TextDescription24",
        Keywords = new[] { "ocr", "recognize", "scan", "text from picture", "screenshot", "copilot+" },
        Summary = Strings.Get("ReadTextInImageAction_Summary"),
        Description = Strings.Get("ReadTextInImageAction_Description"),
        InputKinds = new[] { ContentKind.Image }, OutputKind = ContentKind.Text, OutputName = Strings.Get("ReadTextInImageAction_OutputName"),
        Parameters = new[] { ImageParams.Images() },
    };
    public override ActionDescriptor Descriptor => D;

    public override async Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var images = await ctx.GetImagesAsync("images");
        if (images.Count == 0) throw new ActionException(Strings.Get("CompressMediaAction_Error_ThereAreNoPictures"));
        if (await OnDeviceImaging.UnavailableReasonAsync(ctx.CancellationToken) is { } why) throw new ActionException(why);
        var imaging = OnDeviceImaging.Provider!;
        var texts = new List<string>();
        foreach (var img in images)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            var bytes = await File.ReadAllBytesAsync(img.Path, ctx.CancellationToken);
            texts.Add(await imaging.RecognizeTextAsync(bytes, ctx.CancellationToken) ?? "");
        }
        return ContentValue.Texts(texts);
    }
}
