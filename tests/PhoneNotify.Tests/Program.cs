using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Tests;
using PhoneNotify.Tests.Probes;
using PhoneNotify.Tests.Suites;

internal static class TestProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable(AdbCliShim.ShimEnableEnv) == "1")
        {
            return AdbCliShim.Run(args);
        }

        if (args.Length == 2 && args[0] == "--native-source")
        {
            return OptionalProbes.RunNativeSdlSource(args[1]);
        }

        if (args.Length == 1 && args[0] == "--native-drag-test")
        {
            return OptionalProbes.RunVisualResizeProbe(manualDrag: true);
        }

        if (args.Length == 1 && args[0] == "--visual-resize-test")
        {
            return OptionalProbes.RunVisualResizeProbe(manualDrag: false);
        }

        if (args.Length == 3 && args[0] == "--live-screen-probe")
        {
            return OptionalProbes.RunLiveScreenProbe(args[1], args[2]);
        }

        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.SystemAware);
        WindowsFormsSynchronizationContext.AutoInstall = false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        string? filter = null;
        string? previewOut = null;
        bool previewOnly = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--filter" && i + 1 < args.Length)
            {
                filter = args[++i];
            }
            else if (args[i] == "--render-preview")
            {
                previewOnly = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    previewOut = args[++i];
                }
            }
            else if (args[i] == "--preview-out" && i + 1 < args.Length)
            {
                previewOut = args[++i];
            }
        }

        string root = AppContext.BaseDirectory;
        try
        {
            if (previewOnly)
            {
                string targetDir = previewOut ?? Path.Combine(root, "previews");
                UiAndDwmTests.RunOffscreenPreviewChecks(targetDir);
                Console.WriteLine($"PASS: Offscreen preview & layout checks -> {targetDir}");
                return 0;
            }

            var runner = new TestRunner();
            DomainAndParserTests.Register(runner);
            StorageAndSyncTests.Register(runner);
            PhysicalScreenAndHubTests.Register(runner);
            InputAndWorkbenchTests.Register(runner);
            UiAndDwmTests.Register(runner);

            if (string.IsNullOrWhiteSpace(filter))
            {
                runner.Add("UI/Offscreen render & high-DPI layout verification", () =>
                {
                    string targetDir = previewOut ?? Path.Combine(root, "previews");
                    UiAndDwmTests.RunOffscreenPreviewChecks(targetDir);
                });
            }

            var results = runner.RunAllOnUiThread(filter);
            File.WriteAllLines(Path.Combine(root, "test-results.txt"), results);
            File.Delete(Path.Combine(root, "test-failure.txt"));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            File.WriteAllText(Path.Combine(root, "test-failure.txt"), ex.ToString());
            return 1;
        }
    }
}
