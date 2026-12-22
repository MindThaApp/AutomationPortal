using System.Windows;
using System.Windows.Controls;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.Editor.UI;
using AutomationPortal.Editor.ViewModels;
using Xunit;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.Editor.Tests;

public class ResultsDrawerSelectableTests
{
    private static void OnSta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static IEnumerable<DependencyObject> LogicalTree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep)
                foreach (var nested in LogicalTree(dep))
                    yield return nested;
        }
    }

    [Fact]
    public void Status_activity_dry_run_and_failed_error_are_selectable_with_copy_details()
    {
        OnSta(() =>
        {
            using var host = new TestHost();
            var context = new EditorContext(host.Services, ActionRegistry.CreateWithBuiltIns());
            var shortcut = new Shortcut { Name = "Drawer Test" };
            var vm = new EditorViewModel(context, shortcut, isNew: true);
            try
            {
                var drawer = new ResultsDrawer(vm);

                var nodes = LogicalTree(drawer).ToList();
                Assert.Contains(nodes.OfType<TextBox>(), tb => tb.IsReadOnly && tb.Text == "Ready");

                vm.LastResult = new RunResult
                {
                    RunId = "r0",
                    Status = RunStatus.Succeeded,
                    IsDryRun = true,
                    DryRunPlan = new FileChangePlan(),
                };
                var dryNodes = LogicalTree(drawer).ToList();
                Assert.Contains(dryNodes.OfType<TextBox>(), tb => tb.IsReadOnly && tb.Text == Strings.Get("ResultsDrawer_DryRunBanner"));

                vm.LastResult = new RunResult
                {
                    RunId = "r1",
                    Status = RunStatus.Failed,
                    ErrorMessage = "Failed at step 1: access denied",
                };

                var afterFail = LogicalTree(drawer).ToList();
                var boxes = afterFail.OfType<TextBox>().Where(tb => tb.IsReadOnly).ToList();
                Assert.Contains(boxes, tb => tb.Text.Contains("access denied"));
                Assert.Contains(afterFail.OfType<Button>(), b => string.Equals(b.Content?.ToString(), Strings.Get("ResultsDrawer_CopyDetails"), StringComparison.Ordinal));
            }
            finally
            {
                vm.Detach();
            }
        });
    }
}
