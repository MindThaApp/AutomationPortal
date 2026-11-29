using System.Text.RegularExpressions;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

public class VerbStringTests
{
    [Fact]
    public void Every_file_verb_has_a_resource_string()
    {
        foreach (var verb in Enum.GetValues<FileVerb>())
        {
            var text = verb.Text();
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("FileVerb_", text);
        }
    }

    [Fact]
    public void The_protected_folder_message_names_the_verb_from_the_resource()
    {
        var ex = Assert.Throws<ActionException>(() => ProtectedPaths.Ensure(@"E:\", FileVerb.Rename));
        Assert.Contains(FileVerb.Rename.Text(), ex.Message);
    }

    [Fact]
    public void Recipient_errors_use_the_resource_noun_by_default()
    {
        var ex = Assert.Throws<ActionException>(() => MailTo.ParseRecipients("not-an-address"));
        Assert.Contains(Strings.Get("MailTo_Noun_Recipient"), ex.Message);
    }

    [Fact]
    public void No_message_is_given_an_English_word_as_an_argument()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var literalArg = new Regex(@"Strings\.Format\(\s*""[A-Za-z0-9_]+""[^;]*?,\s*""(move|copy|rename|delete|replace|recipient)""");
        var bad = Directory.EnumerateFiles(Path.Combine(root!, "src", "AutomationPortal.Actions.Documents"), "*.cs", SearchOption.AllDirectories)
            .Where(f => literalArg.IsMatch(File.ReadAllText(f))).ToList();
        Assert.Empty(bad);
        var ensureLiteral = new Regex(@"ProtectedPaths\.Ensure\([^;]*""(move|copy|rename|delete|replace)""\)");
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root!, "src", "AutomationPortal.Actions.Documents"), "*.cs", SearchOption.AllDirectories)
            .Where(f => ensureLiteral.IsMatch(File.ReadAllText(f))));
    }
}
