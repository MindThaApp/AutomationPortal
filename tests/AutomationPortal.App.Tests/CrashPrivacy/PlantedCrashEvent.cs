using System.Text;
using System.Text.Json;
using CrashPrivacy;
using Sentry;
using Sentry.Protocol;
using Xunit;

namespace CrashPrivacy.Tests;

/// <summary>
/// A crash event planted with a user's identifiers (made-up ones): profile path, user name, e-mail, PC name, device id, a module
/// name, stack frame paths and source line, the exception message, user, server name, tags, extras and a breadcrumb.
/// </summary>
internal static class PlantedCrashEvent
{
    public const string Profile = @"C:\Users\Jane Doe";

    public static readonly string[] Planted =
    [
        "Jane", "jdoe", "jane@example.test", "example.test", "TESTPC-01", "TESTPC", "10.1.2.3", "Taxes 2026", "JaneDoe.Plugin",
        "jane-device-0001",
    ];

    public static CrashReportRedactor Redactor() => new("Jane Doe", "TESTPC-01", "EXAMPLE", Profile);

    public static SentryEvent PlantedEvent()
    {
        var evt = new SentryEvent
        {
            ServerName = "TESTPC-01",
            User = new SentryUser { Username = "Jane Doe", Email = "jane@example.test", IpAddress = "10.1.2.3", Id = "jdoe" },
            Message = new SentryMessage { Message = @"Opening C:\Users\Jane Doe\Documents\Taxes 2026.pdf failed for jane@example.test on TESTPC-01" },
            Level = SentryLevel.Error,
        };
        evt.Modules["JaneDoe.Plugin"] = "1.0.0";
        evt.Contexts.Device.Name = "TESTPC-01";
        evt.Contexts.Device.DeviceUniqueIdentifier = "jane-device-0001";
        evt.Contexts.OperatingSystem.Name = "Windows";
        evt.SetTag("user.note", "jane@example.test");
        evt.SetExtra("path", @"C:\Users\Jane Doe\Desktop\Taxes 2026.docx");
        evt.AddBreadcrumb(@"Opened C:\Users\Jane Doe\Documents\Taxes 2026.pdf", "navigation");
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = "System.IO.IOException",
                Value = @"Could not open 'C:\Users\Jane Doe\Documents\Taxes 2026.pdf' for jane@example.test on \\TESTPC-01\share",
                Module = "System.Private.CoreLib",
                Mechanism = new Mechanism { Type = "generic", Handled = false, Description = "Jane Doe on TESTPC-01" },
                Stacktrace = new SentryStackTrace
                {
                    Frames =
                    [
                        new SentryStackFrame
                        {
                            Function = "DocumentOpener.OpenDocument(string path)",
                            Module = "FilesPortal.Core.Documents.DocumentOpener",
                            Package = "FilesPortal.Core, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
                            FileName = @"C:\Users\Jane Doe\source\FilesPortal\DocumentOpener.cs",
                            AbsolutePath = @"C:\Users\Jane Doe\source\FilesPortal\DocumentOpener.cs",
                            ContextLine = "var owner = \"Jane Doe\";",
                            LineNumber = 42,
                        },
                    ],
                },
            },
        ];
        return evt;
    }

    public static string Json(SentryEvent evt)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            evt.WriteTo(writer, null);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static void AssertNothingPlanted(string json)
    {
        foreach (var planted in Planted)
        {
            Assert.DoesNotContain(planted, json, StringComparison.OrdinalIgnoreCase);
        }
    }
}
