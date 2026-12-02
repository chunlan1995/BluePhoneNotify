using System.Text.Json;
using PhoneNotify.Application;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.Tests.Fakes;

namespace PhoneNotify.Tests.Suites;

internal static class PhysicalScreenAndHubTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("ControlHub/Single control channel reused across PhysicalScreen and Workbench leases", async () =>
        {
            var state = new FakeScenarioState();
            var factory = new FakeControlChannelFactory(state);
            await using var hub = new ControlChannelHub(factory);

            var ch1 = await hub.AcquireAsync("dev1", ScrcpyChannelRole.PhysicalScreen, stayAwake: false);
            var ch2 = await hub.AcquireAsync("dev1", ScrcpyChannelRole.Workbench, stayAwake: false);
            Assert.True(ReferenceEquals(ch1, ch2), "Both roles must share the exact same control channel instance");
            Assert.Equal(1, factory.OpenCount, "Only one scrcpy-server control channel should open per device");

            // Releasing workbench must keep channel alive for physical screen
            await hub.ReleaseAsync("dev1", ScrcpyChannelRole.Workbench);
            Assert.True(ch1.Connected, "PhysicalScreen lease must keep shared channel alive");

            // Re-acquiring workbench still reuses the same channel
            var ch3 = await hub.AcquireAsync("dev1", ScrcpyChannelRole.Workbench, stayAwake: false);
            Assert.True(ReferenceEquals(ch1, ch3));
            Assert.Equal(1, factory.OpenCount);

            // Releasing physical screen while workbench is active keeps channel alive
            await hub.ReleaseAsync("dev1", ScrcpyChannelRole.PhysicalScreen);
            Assert.True(ch1.Connected, "Workbench lease must keep shared channel alive");

            // Releasing final lease disposes the channel cleanly
            await hub.ReleaseAsync("dev1", ScrcpyChannelRole.Workbench);
            Assert.False(ch1.Connected, "Channel must dispose once all leases are released");
        });

        runner.Add("Screen/Messages-only startup auto-off once per connection & clean exit restoration", async () =>
        {
            using var dir = new TempTestDirectory("screen-basic");
            var state = new FakeScenarioState();
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);

            Assert.Null(app.MainForm.Workbench, "Messages-only run must not instantiate workbench");
            Assert.Equal(1, state.SnapshotCalls().Count(c => c == "panel-off"), "Startup auto-off must happen once");
            Assert.Equal(1, ReadPendingCount(paths.ScreenJournalPath), "Ownership must be journaled");

            var failures = await app.MainForm.PrepareExitAsync();
            Assert.Equal(0, failures.Count);
            Assert.Equal(1, state.SnapshotCalls().Count(c => c == "panel-on"));
            Assert.Equal(0, ReadPendingCount(paths.ScreenJournalPath));
            Assert.False(state.SnapshotCalls().Any(c => c.Contains("KEYCODE_WAKEUP")), "Exit must not force wakeup");
        });

        runner.Add("Screen/Pre-existing physical OFF is never taken over or restored", async () =>
        {
            using var dir = new TempTestDirectory("screen-preoff");
            var state = new FakeScenarioState { PanelOn = false };
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            await app.MainForm.PrepareExitAsync();

            Assert.False(state.SnapshotCalls().Any(c => c is "panel-off" or "panel-on"), "Pre-existing OFF must remain untouched");
        });

        runner.Add("Screen/Workspace and Messages share physical screen state, commands & exit ownership", async () =>
        {
            using var dir = new TempTestDirectory("screen-shared");
            var state = new FakeScenarioState();
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory, videoFactoryOverride: new FakeVideoProcessFactory());
            app.MainForm.CreateControl();
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            TestRunner.PumpUntil(() => app.MainForm.ScreenStateText.Contains("已关闭"));

            app.MainForm.SwitchPage(1);
            Assert.NotNull(app.MainForm.Workbench, "Workbench should initialize on page switch");

            await app.MainForm.Workbench!.Controller.SetPhysicalScreenAsync(true);
            TestRunner.PumpUntil(() => app.MainForm.Workbench.PhysicalScreenText.Contains("亮屏"));
            Assert.True(state.IsPanelOn() && ReadPendingCount(paths.ScreenJournalPath) == 0, "Wake must clear journal");

            await app.MainForm.Workbench.Controller.SetPhysicalScreenAsync(false);
            Assert.True(!state.IsPanelOn() && ReadPendingCount(paths.ScreenJournalPath) == 1, "Off must journal ownership");

            var failures = await app.MainForm.PrepareExitAsync();
            Assert.Equal(0, failures.Count);
            Assert.True(state.IsPanelOn() && ReadPendingCount(paths.ScreenJournalPath) == 0, "Exit must restore workspace off");
        });

        runner.Add("Screen/Pre-API 35 retains direct scrcpy workbench control path", async () =>
        {
            using var dir = new TempTestDirectory("screen-oldapi");
            var state = new FakeScenarioState { SdkVersion = 34 };
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory, videoFactoryOverride: new FakeVideoProcessFactory());
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            app.MainForm.SwitchPage(1);

            Assert.Null(app.MainForm.Workbench!.Controller.SharedPhysicalScreenControl,
                "Pre-API 35 must keep SharedPhysicalScreenControl null so direct scrcpy power path is used");
            await app.MainForm.PrepareExitAsync();
        });

        runner.Add("Screen/Failed restoration retains journal and recovers cleanly on next startup", async () =>
        {
            foreach (bool noop in new[] { false, true })
            {
                using var dir = new TempTestDirectory("screen-fail");
                var state = new FakeScenarioState { RestoreFails = !noop, RestoreNoop = noop };
                var adb = new FakeAdbClient(state);
                var factory = new FakeControlChannelFactory(state);
                var paths = new AppPaths(dir.Path);

                using (var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory))
                {
                    await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
                    var failures = await app.MainForm.PrepareExitAsync();
                    Assert.Equal(1, failures.Count, "Failure must be surfaced");
                    Assert.Equal(1, ReadPendingCount(paths.ScreenJournalPath), "Journal must survive failed restore");
                }

                // Fresh controller recovers once phone responds normally
                state.RestoreFails = false;
                state.RestoreNoop = false;
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var recovery = new PhysicalScreenService(adb, hub, new ScreenJournalStore(paths.ScreenJournalPath));
                await recovery.RecoverConnectedAsync(["review-synthetic"]);
                Assert.Equal(0, ReadPendingCount(paths.ScreenJournalPath));
                Assert.True(state.IsPanelOn(), "Fresh controller must restore physical panel ON");
            }
        });

        runner.Add("Screen/Exit waits for in-flight slow startup power-off before restoring", async () =>
        {
            using var dir = new TempTestDirectory("screen-race");
            var state = new FakeScenarioState { SlowOffDelayMs = 400 };
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory);
            app.Monitor.Start();
            TestRunner.PumpUntil(() => state.SnapshotCalls().Contains("panel-off"));

            var failures = await app.MainForm.PrepareExitAsync();
            Assert.Equal(0, failures.Count);
            var cmds = state.SnapshotCalls();
            Assert.True(Array.LastIndexOf(cmds, "panel-on") > Array.LastIndexOf(cmds, "panel-off") && state.IsPanelOn(),
                "Restore panel-on must run strictly after in-flight panel-off completes");
        });

        runner.Add("Screen/Legacy recovery journal, off-noop, unknown-panel & asleep exit invariants", async () =>
        {
            using var dir = new TempTestDirectory("screen-recovery");
            var paths = new AppPaths(dir.Path);

            // 1. Legacy reset requires logical display ON readback before clearing journal
            {
                var state = new FakeScenarioState { PanelOn = false, LegacyLogicalDisplayOn = false };
                File.WriteAllText(paths.ScreenJournalPath, "[\"review-synthetic\"]");
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var svc = new PhysicalScreenService(new FakeAdbClient(state), hub, new ScreenJournalStore(paths.ScreenJournalPath));
                var failures = await svc.RestoreAllAsync();
                Assert.Equal(1, failures.Count);
                Assert.Equal(1, ReadPendingCount(paths.ScreenJournalPath));
                Assert.False(state.SnapshotCalls().Contains("panel-on"), "Must not send panel-on if legacy reset failed");
            }

            // 2. Legacy recovery runs cmd display power-reset 0 when healthy
            {
                var state = new FakeScenarioState { PanelOn = false, LegacyLogicalDisplayOn = true };
                File.WriteAllText(paths.ScreenJournalPath, "[\"review-synthetic\"]");
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var svc = new PhysicalScreenService(new FakeAdbClient(state), hub, new ScreenJournalStore(paths.ScreenJournalPath));
                await svc.RecoverConnectedAsync(["review-synthetic"]);
                Assert.True(state.SnapshotCalls().Any(c => c.Contains("cmd display power-reset 0")));
                Assert.Equal(0, ReadPendingCount(paths.ScreenJournalPath));
            }

            // 3. Failed OFF readback throws and retains journal
            {
                var state = new FakeScenarioState { OffNoop = true };
                File.WriteAllText(paths.ScreenJournalPath, "{}");
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var svc = new PhysicalScreenService(new FakeAdbClient(state), hub, new ScreenJournalStore(paths.ScreenJournalPath));
                await Assert.ThrowsAsync<IOException>(() => svc.SetAsync("review-synthetic", false), "Off noop must throw");
                Assert.Equal(1, ReadPendingCount(paths.ScreenJournalPath));
            }

            // 4. Unknown physical panel state refuses OFF without changing device
            {
                var state = new FakeScenarioState { UnknownPanel = true };
                File.WriteAllText(paths.ScreenJournalPath, "{}");
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var svc = new PhysicalScreenService(new FakeAdbClient(state), hub, new ScreenJournalStore(paths.ScreenJournalPath));
                await Assert.ThrowsAsync<IOException>(() => svc.SetAsync("review-synthetic", false), "Unknown panel must refuse OFF");
                Assert.Equal(0, ReadPendingCount(paths.ScreenJournalPath));
                Assert.False(state.SnapshotCalls().Contains("panel-off"));
            }

            // 5. Sleeping device on exit does not wake or send panel-on
            {
                var state = new FakeScenarioState();
                File.WriteAllText(paths.ScreenJournalPath, "{}");
                await using var hub = new ControlChannelHub(new FakeControlChannelFactory(state));
                await using var svc = new PhysicalScreenService(new FakeAdbClient(state), hub, new ScreenJournalStore(paths.ScreenJournalPath));
                await svc.SetAsync("review-synthetic", false);
                state.Wakefulness = "Asleep";
                var failures = await svc.RestoreAllAsync();
                Assert.Equal(0, failures.Count);
                Assert.False(state.SnapshotCalls().Contains("panel-on"), "Sleeping device must not get panel-on");
                Assert.False(state.SnapshotCalls().Any(c => c.Contains("KEYCODE_WAKEUP")));
                Assert.Equal(0, ReadPendingCount(paths.ScreenJournalPath));
            }
        });

        runner.Add("Screen/StartupScreenPolicy arms once per connection and rearms on reconnect", () =>
        {
            var policy = new StartupScreenPolicy();
            policy.UpdateDevice("usb");
            Assert.False(policy.TryClaim(false), "Disabled auto-off must not claim");
            Assert.True(policy.TryClaim(true), "First enabled claim must succeed");
            Assert.False(policy.TryClaim(true), "Second claim on same connection must fail");

            policy.UpdateDevice(null);
            policy.UpdateDevice("usb");
            Assert.True(policy.TryClaim(true), "Reconnect must re-arm startup auto-off");
        });
    }

    private static int ReadPendingCount(string journalPath)
    {
        if (!File.Exists(journalPath))
        {
            return 0;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(journalPath));
        return doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.GetArrayLength()
            : doc.RootElement.EnumerateObject().Count();
    }
}
