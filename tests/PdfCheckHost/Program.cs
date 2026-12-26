// A PDF that never ends.
if (Environment.GetEnvironmentVariable("PDF_CHECK_HANGS") is not null) { Console.WriteLine("ready"); Thread.Sleep(Timeout.Infinite); }
// Something else writes a line before the process ends.
if (Environment.GetEnvironmentVariable("PDF_CHECK_NOISE") is not null) { Console.WriteLine("ready\nsomething else"); return 1; }
return AutomationPortal.Actions.Documents.PdfCheck.RunWorker(args);
