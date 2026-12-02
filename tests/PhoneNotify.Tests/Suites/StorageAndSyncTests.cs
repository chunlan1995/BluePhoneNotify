using System.Text;
using System.Text.Json;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.Tests.Fakes;

namespace PhoneNotify.Tests.Suites;

internal static class StorageAndSyncTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("Storage/JsonlMessageStore tail quarantine, newline repair, read-only load & batch append", async () =>
        {
            using var dir = new TempTestDirectory("history");
            string history = Path.Combine(dir.Path, "messages.jsonl");
            var msg = new PhoneMessage("valid", "review-synthetic", "短信", "synthetic", "P1 synthetic body", DateTimeOffset.Now);

            string validJson = JsonSerializer.Serialize(msg);
            byte[] prefix = Encoding.UTF8.GetBytes(validJson + "\r\n");
            byte[] damaged = Encoding.UTF8.GetBytes("{\"Id\":\"cut-off-中文");
            File.WriteAllBytes(history, prefix.Concat(damaged).ToArray());

            string? backup = JsonlMessageStore.RepairTail(history);
            Assert.NotNull(backup, "Damaged tail must produce quarantine backup");
            Assert.True(File.ReadAllBytes(backup!).SequenceEqual(damaged), "Quarantined bytes must match exactly");
            Assert.True(File.ReadAllBytes(history).SequenceEqual(prefix), "Valid prefix must remain untouched");

            using var store = new JsonlMessageStore(history);
            await store.AppendAsync(msg with { Id = "new" });
            Assert.Equal(2, File.ReadAllLines(history).Length);

            // Complete last record without trailing newline is preserved & separated
            File.WriteAllText(history, validJson);
            Assert.Null(JsonlMessageStore.RepairTail(history), "Complete record without newline must not be quarantined");
            await store.AppendAsync(msg with { Id = "new-2" });
            Assert.Equal(2, File.ReadAllLines(history).Length);

            // Healthy read-only history does not require write access
            File.SetAttributes(history, FileAttributes.ReadOnly);
            try
            {
                Assert.Null(JsonlMessageStore.RepairTail(history), "Read-only healthy history must load without write access");
            }
            finally
            {
                File.SetAttributes(history, FileAttributes.Normal);
            }

            // Mid-run interrupted UTF-8 repaired on append
            File.WriteAllBytes(history, [(byte)'{', 0xE4, 0xB8]);
            string? midRunBackup = await store.AppendAsync(msg with { Id = "after-write-error" });
            Assert.NotNull(midRunBackup, "Interrupted UTF-8 must be quarantined on append");
            Assert.Equal(1, File.ReadAllLines(history).Length);

            // Locked file write denial leaves source unchanged
            File.WriteAllBytes(history, damaged);
            using (var locked = new FileStream(history, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Assert.ThrowsAsync<IOException>(() => store.AppendAsync(msg with { Id = "locked" }), "Locked file must throw IOException");
            }
            Assert.True(File.ReadAllBytes(history).SequenceEqual(damaged), "Failed save must leave source intact");

            // Batch append persists 200 messages cleanly in one flush
            File.Delete(history);
            var batch = Enumerable.Range(0, 200)
                .Select(i => msg with { Id = "batch-" + i, Body = "正文 " + i })
                .ToList();
            await store.AppendBatchAsync(batch);
            var loaded = await store.LoadAsync();
            Assert.Equal(200, loaded.Messages.Count);
            Assert.Equal(0, loaded.DamagedLineCount);
        });

        runner.Add("Storage/ScreenJournalStore legacy array, object format & corrupt JSON quarantine", () =>
        {
            using var dir = new TempTestDirectory("journal");
            string path = Path.Combine(dir.Path, "screen-restore.json");
            var store = new ScreenJournalStore(path);

            File.WriteAllText(path, "[\"dev-1\"]");
            var legacy = store.Load();
            Assert.True(legacy.Count == 1 && legacy["dev-1"], "Legacy array entry must map to true");

            File.WriteAllText(path, "{\"dev-2\":false}");
            var modern = store.Load();
            Assert.True(modern.Count == 1 && !modern["dev-2"], "Modern object entry must preserve bool value");

            File.WriteAllText(path, "{corrupt-json");
            var recovered = store.Load();
            Assert.Equal(0, recovered.Count, "Corrupt journal should recover to empty instead of crashing");
            Assert.True(Directory.GetFiles(dir.Path, "screen-restore.json.damaged-*").Length == 1,
                "Corrupt journal should be quarantined");
        });

        runner.Add("Sync/Notification failures do not block SMS & SMS failure does not block notifications", async () =>
        {
            foreach (bool badFormat in new[] { false, true })
            {
                using var dir = new TempTestDirectory("sync-notif");
                var state = new FakeScenarioState
                {
                    NotificationDenied = !badFormat,
                    NotificationBadFormat = badFormat
                };
                var adb = new FakeAdbClient(state);
                var paths = new AppPaths(dir.Path);
                using var store = new JsonlMessageStore(paths.MessagesHistoryPath);
                var sync = new MessageSyncService(adb, store, new SmsTextExporter(paths));

                var batch1 = await sync.SyncDevicesAsync(["review-synthetic"], null, CancellationToken.None);
                string savedText = File.ReadAllText(paths.MessagesHistoryPath);
                Assert.True(savedText.Contains("P1 synthetic SMS"), "Notification error must not block SMS saving");
                Assert.True(batch1.DeviceStatuses.Any(s => s.Contains("新短信监控中") && s.Contains("通知读取或保存失败")),
                    "Status must expose independent notification error and SMS healthy state");
            }

            // SMS denied must not block notifications
            {
                using var dir = new TempTestDirectory("sync-sms");
                var state = new FakeScenarioState { SmsDenied = true };
                var adb = new FakeAdbClient(state);
                var paths = new AppPaths(dir.Path);
                using var store = new JsonlMessageStore(paths.MessagesHistoryPath);
                var sync = new MessageSyncService(adb, store, new SmsTextExporter(paths));

                await sync.SyncDevicesAsync(["review-synthetic"], null, CancellationToken.None);
                var batch2 = await sync.SyncDevicesAsync(["review-synthetic"], null, CancellationToken.None);
                string savedText = File.ReadAllText(paths.MessagesHistoryPath);
                Assert.True(savedText.Contains("P1 synthetic notification"), "SMS error must not block notification saving");
                Assert.True(batch2.DeviceStatuses.Any(s => s.Contains("新短信读取或保存失败")),
                    "Status must surface SMS failure");
            }
        });

        runner.Add("Sync/Phone clock behind PC clock still captures new SMS & SDK version is cached", async () =>
        {
            using var dir = new TempTestDirectory("sync-clock");
            var state = new FakeScenarioState
            {
                PhoneClockOffsetMs = -120_000 // Phone is 2 minutes behind PC clock
            };
            var adb = new FakeAdbClient(state);
            var factory = new FakeControlChannelFactory(state);
            var paths = new AppPaths(dir.Path);

            using var app = Program.BuildApplication(paths, previewMode: false, adbOverride: adb, channelFactoryOverride: factory);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);
            await app.Monitor.RunSingleIterationAsync(CancellationToken.None);

            // SDK version must only be queried ONCE across 3 poll iterations!
            int sdkCalls = state.SnapshotCalls().Count(c => c.Contains("getprop ro.build.version.sdk"));
            Assert.Equal(1, sdkCalls, "ro.build.version.sdk must be cached per connection");

            // Phone clock cursor must have queried phone time and captured SMS despite -2m offset
            string historyText = File.ReadAllText(paths.MessagesHistoryPath);
            Assert.True(historyText.Contains("P1 synthetic SMS"), "Clock-skewed phone SMS must not be missed");

            var failures = await app.Monitor.StopAndRestoreAsync();
            Assert.Equal(0, failures.Count);
        });
    }
}
