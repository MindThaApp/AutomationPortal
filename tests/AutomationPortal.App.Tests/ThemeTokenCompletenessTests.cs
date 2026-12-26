using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// A theme dictionary never falls back to another one: the app swaps the whole Light, Dark or High Contrast set in, so a key that one set lacks is a
/// crash or an unstyled control at runtime. Every key (Ds and Flow alike) is defined in all three sets, and every Ds or Flow key the XAML or the code
/// asks for is defined somewhere.
/// </summary>
public class ThemeTokenCompletenessTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string[] Sets = { "Tokens.Light.xaml", "Tokens.Dark.xaml", "Tokens.HighContrast.xaml" };

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string Resources(string name) => Path.Combine(Root(), "src", "AutomationPortal.Editor", "Resources", name);

    private static IEnumerable<string> Sources(params string[] patterns) =>
        new[] { "AutomationPortal.App", "AutomationPortal.Editor" }
            .SelectMany(p => patterns.SelectMany(pat => Directory.EnumerateFiles(Path.Combine(Root(), "src", p), pat, SearchOption.AllDirectories)))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));

    private static HashSet<string> KeysOf(string path) =>
        XDocument.Load(path).Descendants().Select(e => (string?)e.Attribute(X + "Key")).Where(k => k is not null).Select(k => k!).ToHashSet();

    [Fact]
    public void Light_Dark_and_High_Contrast_each_define_every_key_of_every_family()
    {
        var light = KeysOf(Resources(Sets[0]));
        var dark = KeysOf(Resources(Sets[1]));
        var contrast = KeysOf(Resources(Sets[2]));
        Assert.Contains("FlowIdentityBrush", light);
        Assert.Contains("FlowSuccessBrush", light);
        Assert.True(light.SetEquals(dark),
            $"Dark lacks: {string.Join(", ", light.Except(dark).OrderBy(k => k))}; and has extra: {string.Join(", ", dark.Except(light).OrderBy(k => k))}");
        // High Contrast also maps the WPF-UI control brushes to system colours, so it may hold more; it may never hold fewer.
        var lacking = light.Union(dark).Except(contrast).OrderBy(k => k).ToList();
        Assert.True(lacking.Count == 0, "High Contrast lacks: " + string.Join(", ", lacking));
    }

    [Fact]
    public void Every_Ds_or_Flow_key_the_xaml_or_the_code_asks_for_is_defined_in_a_resource_dictionary_or_set_at_run_time()
    {
        var defined = Sources("*.xaml").SelectMany(f => KeysOf(f)).ToHashSet();
        // Keys the code puts into the application's resources itself (Resources["X"] = ... / Resources.Add("X", ...)).
        var code = Sources("*.cs").Select(File.ReadAllText).ToList();
        foreach (var text in code)
        {
            foreach (Match m in Regex.Matches(text, @"Resources\[""((?:Ds|Flow)\w+)""\]\s*=")) defined.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, @"Resources\.Add\(""((?:Ds|Flow)\w+)""")) defined.Add(m.Groups[1].Value);
        }

        var asked = new Dictionary<string, string>();
        foreach (var f in Sources("*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{(?:DynamicResource|StaticResource)\s+((?:Ds|Flow)\w+)\}"))
                asked.TryAdd(m.Groups[1].Value, Path.GetFileName(f));
        foreach (var f in Sources("*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"(?:SetResourceReference\([^;]*?|TryFindResource\(|FindResource\(|Resources\[)""((?:Ds|Flow)\w+)"""))
                asked.TryAdd(m.Groups[1].Value, Path.GetFileName(f));

        var missing = asked.Where(a => !defined.Contains(a.Key)).Select(a => $"{a.Key} (asked in {a.Value})").OrderBy(s => s).ToList();
        Assert.True(missing.Count == 0, "Not defined anywhere: " + string.Join(", ", missing));

        // And a key that the theme sets define is defined in all three (so asking for it works in every theme).
        var light = KeysOf(Resources(Sets[0]));
        foreach (var set in Sets.Skip(1))
        {
            var other = KeysOf(Resources(set));
            Assert.True(asked.Keys.Where(light.Contains).All(other.Contains), $"{set} lacks a key the app asks for");
        }
    }
}
