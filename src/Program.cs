using PhoneNotify.Application;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.UI;
using PhoneNotify.UI.Workbench;

namespace PhoneNotify;

internal static class Program
{
    private const string SingleInstanceMutexName = "Local\\PhoneNotify_USB_1";
    private const string ShowWindowEventName = "Local\\PhoneNotify_USB_1_Show";

    [STAThread]
    private static void Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable(AdbCliShim.ShimEnableEnv) == "1")
        {
            Environment.Exit(AdbCliShim.Run(args));
            return;
        }

        bool uiTest = args.Contains("--ui-test", StringComparer.OrdinalIgnoreCase);

        if (uiTest)
        {
            ApplicationConfiguration.Initialize();
            using (var previewApp = BuildApplication(new AppPaths(), previewMode: true))
            {
                System.Windows.Forms.Application.Run(previewApp.MainForm);
            }

            Environment.Exit(0);
            return;
        }

        using (var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance))
        {
            if (!isFirstInstance)
            {
                TrySignalExistingInstance();
                return;
            }

            using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            ApplicationConfiguration.Initialize();

            try
            {
                var paths = new AppPaths();
                paths.MigrateLegacyDataIfPresent();

                var extractor = new BundledToolsExtractor(paths);
                extractor.EnsureAdb();

                using var app = BuildApplication(paths, previewMode: false, extractor: extractor, showWindowEvent: showEvent);
                System.Windows.Forms.Application.Run(app.MainForm);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "手机模拟器与消息同步启动失败");
            }
        }

        Environment.Exit(0);
    }

    internal static AppHost BuildApplication(
        AppPaths paths,
        bool previewMode,
        IAdbClient? adbOverride = null,
        IControlChannelFactory? channelFactoryOverride = null,
        IVideoProcessFactory? videoFactoryOverride = null,
        BundledToolsExtractor? extractor = null,
        EventWaitHandle? showWindowEvent = null)
    {
        extractor ??= new BundledToolsExtractor(paths);
        IAdbClient adb = adbOverride ?? new AdbClient(paths.AdbExecutablePath);
        IControlChannelFactory channelFactory = channelFactoryOverride ?? new ScrcpyControlChannelFactory(adb, extractor);
        IVideoProcessFactory videoFactory = videoFactoryOverride ?? new ScrcpyVideoProcessFactory(extractor, adb);

        var channelHub = new ControlChannelHub(channelFactory);
        var messageStore = new JsonlMessageStore(paths.MessagesHistoryPath);
        var smsExporter = new SmsTextExporter(paths);
        var screenJournal = new ScreenJournalStore(paths.ScreenJournalPath);
        var profileStore = new GameProfileStore(paths.DataDirectory);
        var emulatorSettingsStore = new EmulatorSettingsStore(paths.EmulatorSettingsPath);

        var screenService = new PhysicalScreenService(adb, channelHub, screenJournal);
        var messageSync = new MessageSyncService(adb, messageStore, smsExporter);
        var monitor = new DeviceMonitorService(adb, screenService, messageSync);
        var deviceTools = new DeviceToolsService(adb, paths);
        var adbDoctor = new AdbDoctorService(adb, paths, extractor);
        var appUpdater = new AppUpdateService();

        WorkbenchView CreateWorkbench()
        {
            var controller = new WorkbenchController(
                adb,
                videoFactory,
                channelHub,
                profileStore,
                paths,
                previewMode,
                emulatorSettingsStore,
                deviceTools);
            return new WorkbenchView(controller);
        }

        var mainForm = new MainForm(
            paths,
            monitor,
            deviceTools,
            CreateWorkbench,
            showWindowEvent,
            previewMode,
            adbDoctor,
            appUpdater);

        return new AppHost(mainForm, monitor, screenService, messageSync, deviceTools, channelHub, messageStore, profileStore);
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
            existingEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            MessageBox.Show("程序已运行，请查看右下角托盘。");
        }
    }
}

internal sealed class AppHost : IDisposable
{
    public MainForm MainForm { get; }
    public DeviceMonitorService Monitor { get; }
    public PhysicalScreenService ScreenService { get; }
    public MessageSyncService MessageSync { get; }
    public DeviceToolsService DeviceTools { get; }
    public ControlChannelHub ChannelHub { get; }
    public JsonlMessageStore MessageStore { get; }
    public GameProfileStore ProfileStore { get; }

    public AppHost(
        MainForm mainForm,
        DeviceMonitorService monitor,
        PhysicalScreenService screenService,
        MessageSyncService messageSync,
        DeviceToolsService deviceTools,
        ControlChannelHub channelHub,
        JsonlMessageStore messageStore,
        GameProfileStore profileStore)
    {
        MainForm = mainForm;
        Monitor = monitor;
        ScreenService = screenService;
        MessageSync = messageSync;
        DeviceTools = deviceTools;
        ChannelHub = channelHub;
        MessageStore = messageStore;
        ProfileStore = profileStore;
    }

    public void Dispose()
    {
        try { MainForm.Dispose(); } catch { }

        // Dispose async services on a background threadpool task with a hard 2s bound so the STA UI thread never deadlocks!
        try
        {
            Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await Monitor.StopAndRestoreAsync(cts.Token).ConfigureAwait(false); } catch { }
                try { await Monitor.DisposeAsync().ConfigureAwait(false); } catch { }
                try { await ChannelHub.DisposeAsync().ConfigureAwait(false); } catch { }
            }).Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        try { MessageStore.Dispose(); } catch { }
        try { LocalAdbForwardBridge.Shared.Dispose(); } catch { }
    }
}
