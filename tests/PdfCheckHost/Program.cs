// A PDF that never ends.
if (Environment.GetEnvironmentVariable("PDF_CHECK_HANGS") is not null) { Console.WriteLine("ready"); Thread.Sleep(Timeout.Infinite); }
return AutomationPortal.Actions.Documents.PdfCheck.RunWorker(args);
