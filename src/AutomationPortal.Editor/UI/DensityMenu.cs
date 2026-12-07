using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationPortal.Core;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AutomationPortal.Editor.UI;

/// <summary>
/// Shared right-click and toolbar-menu density switcher (Dense, Compact, Comfortable, Spacious).
/// Attaches cleanly to any toolbar, header bar, or title bar and requests a persisted update via <see cref="DensityPreference"/>.
/// </summary>
public static class DensityMenu
{
    private static readonly (Density Choice, string Key)[] Choices =
    {
        (Density.Dense, "DensityMenu_Dense"),
        (Density.Compact, "DensityMenu_Compact"),
        (Density.Comfortable, "DensityMenu_Comfortable"),
        (Density.Spacious, "DensityMenu_Spacious"),
    };

    public static ContextMenu Create()
    {
        var menu = new ContextMenu();
        var headerText = Strings.Get("DensityMenu_Header");
        var header = new MenuItem { Header = headerText, IsEnabled = false };
        AutomationProperties.SetName(header, headerText);
        menu.Items.Add(header);
        menu.Items.Add(new Separator());

        var radios = PopulateItems(menu.Items);
        menu.Opened += (_, _) => SyncChecked(radios);
        return menu;
    }

    /// <summary>Creates a submenu item for keyboard-accessible toolbar menus (e.g. the editor's More button).</summary>
    public static MenuItem CreateSubmenu()
    {
        var label = Strings.Get("ShortcutEditorWindow_ButtonDensity");
        var tip = Strings.Get("DensityMenu_Tooltip");
        var parent = new MenuItem
        {
            Header = label,
            Icon = new SymbolIcon { Symbol = SymbolRegular.TextAlignJustify24 },
            ToolTip = tip,
        };
        AutomationProperties.SetName(parent, label);
        AutomationProperties.SetHelpText(parent, tip);
        var radios = PopulateItems(parent.Items);
        parent.SubmenuOpened += (_, _) => SyncChecked(radios);
        return parent;
    }

    public static void Attach(FrameworkElement target)
    {
        target.ContextMenu = Create();
    }

    private static List<(Density Choice, MenuItem Item)> PopulateItems(ItemCollection items)
    {
        var list = new List<(Density Choice, MenuItem Item)>(Choices.Length);
        var tip = Strings.Get("DensityMenu_Tooltip");
        foreach (var (choice, key) in Choices)
        {
            var label = Strings.Get(key);
            var item = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = DensityPreference.Current == choice,
                ToolTip = tip,
            };
            AutomationProperties.SetName(item, label);
            AutomationProperties.SetHelpText(item, tip);
            AutomationProperties.SetAutomationId(item, "DensityMenu_" + choice);
            var captured = choice;
            item.Click += (_, _) => DensityPreference.RequestChange(captured);
            items.Add(item);
            list.Add((choice, item));
        }
        return list;
    }

    private static void SyncChecked(List<(Density Choice, MenuItem Item)> radios)
    {
        var current = DensityPreference.Current;
        foreach (var (choice, item) in radios) item.IsChecked = choice == current;
    }
}
