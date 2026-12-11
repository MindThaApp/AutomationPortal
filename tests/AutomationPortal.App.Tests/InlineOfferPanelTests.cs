using System.IO;
using Xunit;

namespace AutomationPortal.App.Tests;

public class InlineOfferPanelTests
{
    private static string Src(params string[] p)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App")))
                return File.ReadAllText(Path.Combine(new[] { dir.FullName, "src", "AutomationPortal.App" }.Concat(p).ToArray()));
        throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Trial_summary_and_upgrade_offer_use_the_inline_panel_not_a_window()
    {
        Assert.DoesNotContain("FlowDialog", Src("Dialogs", "TrialEndedDialog.cs"));
        Assert.DoesNotContain("FlowDialog", Src("Dialogs", "UpgradeDialog.cs"));
        Assert.Contains("InlineOffers.ShowAsync", Src("Dialogs", "TrialEndedDialog.cs"));
        Assert.Contains("InlineOffers.ShowAsync", Src("Dialogs", "UpgradeDialog.cs"));
        Assert.DoesNotContain("FlowDialog", Src("Dialogs", "GetAiReadySheet.cs"));
        Assert.Contains("InlineOffers.ShowAsync", Src("Dialogs", "GetAiReadySheet.cs"));
    }

    [Fact]
    public void Inline_panel_closes_on_escape_and_restores_focus()
    {
        Assert.Contains("PreviewKeyDown=\"OnOfferKeyDown\"", Src("MainWindow.xaml"));
        var code = Src("MainWindow.Offer.cs");
        Assert.Contains("Key.Escape", code);
        Assert.Contains("_offerReturnFocus", code);
        Assert.Contains("OfferPrimary : (UIElement)OfferClose", code);
    }
}
