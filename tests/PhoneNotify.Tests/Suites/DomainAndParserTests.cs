using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;

namespace PhoneNotify.Tests.Suites;

internal static class DomainAndParserTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("Parsers/SMS multiline, types, IDs, export & JSON roundtrip", () =>
        {
            var sms = SmsDumpParser.Parse(
                "usb",
                "Row: 0 _id=1, address=10086, date=1700000000000, body=测试, body=保留\n第二行\nRow: 1 _id=2, address=123, date=1700000000001, body=hello\n");
            Assert.Equal(2, sms.Count);
            Assert.Equal("测试, body=保留\n第二行", sms[0].Body);
            Assert.Equal(sms[0], JsonSerializer.Deserialize<PhoneMessage>(JsonSerializer.Serialize(sms[0])));

            var sent = SmsDumpParser.Parse(
                "usb",
                "Row: 0 _id=1, address=10086, date=1700000000000, type=2, body=测试\n第二行\nRow: 1 _id=3, address=NULL, date=1700000000001, type=3, body=草稿\n");
            Assert.Equal(2, sent.Count);
            Assert.Equal("短信 / 已发送", sent[0].Kind);
            Assert.Equal("短信 / 草稿", sent[1].Kind);
            Assert.Equal(sms[0].Id, sent[0].Id, "Same serial + _id must keep identical ID");
            Assert.True(sent[0].FormatForExport().Contains("测试\n第二行"), "Export text missing multiline body");
            Assert.Equal(0, SmsDumpParser.Parse("usb", "No result found.\n").Count);
            Assert.True(SmsDumpParser.IsCompleteFullDump("No result found.\n", 0), "Empty dump must be accepted");
            Assert.False(SmsDumpParser.IsCompleteFullDump("Row: 0 broken", 0), "Unparsed row must fail completeness");
        });

        runner.Add("Parsers/Notification active section, GROUP_SUMMARY exclusion & serial-scoped ID", () =>
        {
            string fixture =
                "  Notification List:\n" +
                "    NotificationRecord(x: pkg=test id=1)\n" +
                "      key=abc\n" +
                "        android.title=String (测试)\n" +
                "        android.text=SpannableString (验证码 123456\n第二行)\n" +
                "  Snoozed notifications:\n" +
                "    NotificationRecord(x: pkg=old id=2)\n" +
                "        android.text=String (旧通知)\n";

            var list = NotificationDumpParser.Parse("usb1", fixture);
            Assert.Equal(1, list.Count);
            Assert.Equal("验证码 123456\n第二行", list[0].Body);
            Assert.Equal(list[0].Id, NotificationDumpParser.Parse("usb1", fixture)[0].Id);
            Assert.True(list[0].Id != NotificationDumpParser.Parse("usb2", fixture)[0].Id, "Different serials must differ");

            var summary = NotificationDumpParser.Parse("usb1", fixture.Replace("pkg=test id=1", "pkg=test GROUP_SUMMARY id=1"));
            Assert.Equal(0, summary.Count);
        });

        runner.Add("Parsers/MessageQuery filter, category & ordering", () =>
        {
            var sent = SmsDumpParser.Parse(
                "usb",
                "Row: 0 _id=1, address=10086, date=1700000000000, type=2, body=测试\n第二行\nRow: 1 _id=3, address=NULL, date=1700000000001, type=3, body=草稿\n");
            var notif = new[] { new PhoneMessage("n1", "usb", "通知 / test", "标题", "正文", DateTimeOffset.Now) };

            Assert.Equal(1, MessageQuery.Filter(sent, "第二行").Count);
            Assert.Equal("短信 / 草稿", MessageQuery.Filter(sent, "草稿").Single().Kind);
            Assert.Equal(2, MessageQuery.Filter(sent, "USB").Count);
            var ordered = MessageQuery.Filter(sent, "");
            Assert.True(ordered[0].Time >= ordered[1].Time, "Messages must sort descending");
            Assert.Equal(0, MessageQuery.Filter(sent, "不存在").Count);
            Assert.Equal(2, MessageQuery.Filter(sent, "", MessageCategory.Sms).Count);
            Assert.Equal(0, MessageQuery.Filter(sent, "", MessageCategory.Notification).Count);
            Assert.Equal(1, MessageQuery.Filter(notif, "", MessageCategory.Notification).Count);
        });

        runner.Add("Parsers/SurfaceFlinger ignores virtual & logical displays, handles multi-panel & Doze", () =>
        {
            Assert.Equal(PanelPowerState.Off, SurfaceFlingerParser.ParsePanelState(
                "Display 123\n    powerMode=Off\n\nVirtual Display 9\n    powerMode=On\n"));
            Assert.Equal(PanelPowerState.On, SurfaceFlingerParser.ParsePanelState(
                "Display 1\n    powerMode=Off\nDisplay 2\n    powerMode=On\n"));
            Assert.Equal(PanelPowerState.Doze, SurfaceFlingerParser.ParsePanelState(
                "Display 1\r\n    powerMode=DozeSuspend\r\n"));
            Assert.Equal(PanelPowerState.Unknown, SurfaceFlingerParser.ParsePanelState("type INTERNAL, state ON"));
            Assert.Equal(PanelPowerState.Unknown, SurfaceFlingerParser.ParsePanelState("Display 1\n    powerMode=Future\n"));
        });

        runner.Add("Parsers/DeviceStatus normal, negative thermal sensors, kB RAM & empty fallback", () =>
        {
            var status = DeviceStatusParser.Parse(
                "level: 90\nstatus: 2\ntemperature: 291\nvoltage: 4120",
                "Thermal Status: 0\nTemperature{mValue=-5.5, mType=0, mName=COLD}\nTemperature{mValue=65.7, mType=0, mName=CPU7}\nTemperature{mValue=-2.3, mType=1, mName=GPU0}",
                "Total RAM: 12,582,912 kB\nFree RAM: 6,291,456 kB",
                "/dev/fuse 220G 83G 137G 38% /storage/emulated");

            Assert.Equal("90%", status.Values["电量"]);
            Assert.Equal("29.1 °C", status.Values["电池温度"]);
            Assert.Equal("65.7 °C", status.Values["CPU 最高传感器"]);
            Assert.Equal("-2.3 °C", status.Values["GPU 最高传感器"]);
            Assert.True(status.Values["共享存储"].Contains("137G"), "Storage should parse available size");
            Assert.True(status.Values["内存"].Contains("6.0 / 12.0"), "RAM should parse kB format");

            var empty = DeviceStatusParser.Parse("", "", "", "");
            Assert.True(empty.IsAllMissing, "Empty status must report all fields missing");
        });

        runner.Add("Parsers/AndroidPathRules shell quoting & /sdcard sandbox validation", () =>
        {
            Assert.Equal("'a'\"'\"'b;$(x)'", AndroidPathRules.QuoteShell("a'b;$(x)"));
            Assert.Equal("/sdcard/Download", AndroidPathRules.ValidateSharedPath("/sdcard/Download/"));

            foreach (string bad in new[] { "/data/data", "/sdcard/../data", "/sdcard/a\nb", "/sdcardevil" })
            {
                Assert.Throws<IOException>(() => AndroidPathRules.ValidateSharedPath(bad), $"Path should be rejected: {bad}");
            }
        });

        runner.Add("Parsers/Mp4BoxValidator accepts moov+64bit mdat and rejects truncated/incomplete", () =>
        {
            using var dir = new TempTestDirectory("mp4");
            string file = Path.Combine(dir.Path, "sample.mp4");

            File.WriteAllBytes(file, [0, 0, 0, 8, 109, 111, 111, 118, 0, 0, 0, 1, 109, 100, 97, 116, 0, 0, 0, 0, 0, 0, 0, 16]);
            Mp4BoxValidator.Validate(file);

            File.WriteAllBytes(file, [0, 0, 0, 20, 109, 100, 97, 116]);
            Assert.Throws<IOException>(() => Mp4BoxValidator.Validate(file), "Truncated MP4 must be rejected");
        });

        runner.Add("Parsers/StreamLogParser, ScrcpyPacketEncoder & StreamArguments", () =>
        {
            Assert.Equal(0, StreamLogParser.ParseOrientation("INFO: Texture (D3D11VA): 1088x2400"));
            Assert.Equal(1, StreamLogParser.ParseOrientation("INFO: Texture (D3D11VA): 2400x1088"));
            Assert.Equal(1, StreamLogParser.ParseOrientation("INFO: Texture: 2400x1080"));
            Assert.Equal(-1, StreamLogParser.ParseOrientation("INFO: unrelated: 1080x2400"));
            Assert.Equal(-1, StreamLogParser.ParseOrientation("INFO: Texture: 0x2400"));

            var args = ScrcpyVideoProcess.BuildArguments("usb", new Size(1080, 2400));
            Assert.True(args.Contains("--window-borderless") &&
                        args.Contains("--window-width=1080") &&
                        args.Contains("--window-height=2400") &&
                        args.Contains("--window-x=-32000") &&
                        args.Contains("--window-y=-32000") &&
                        args.Contains("--serial=usb"), "Stream args missing required flags");

            byte[] packet = ScrcpyPacketEncoder.Touch(7, TouchAction.Down, 100, 200, 2400, 1080);
            Assert.Equal(32, packet.Length);
            Assert.Equal((byte)2, packet[0]);
            Assert.Equal(7L, BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(2)));
        });

        runner.Add("Runtime/BundledToolsExtractor preserves locked files and blocks ZipSlip", () =>
        {
            using var dir = new TempTestDirectory("zip");
            string lockedPath = Path.Combine(dir.Path, "scrcpy.exe");
            File.WriteAllText(lockedPath, "existing runtime");

            using var buffer = new MemoryStream();
            using (var create = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var w = new StreamWriter(create.CreateEntry("scrcpy.exe").Open())) w.Write("replacement");
                using (var w = new StreamWriter(create.CreateEntry("support.dll").Open())) w.Write("support");
            }

            buffer.Position = 0;
            using (var lockHandle = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            using (var read = new ZipArchive(buffer, ZipArchiveMode.Read))
            {
                BundledToolsExtractor.ExtractMissing(read, dir.Path);
            }

            Assert.Equal("existing runtime", File.ReadAllText(lockedPath));
            Assert.Equal("support", File.ReadAllText(Path.Combine(dir.Path, "support.dll")));

            using var evilBuffer = new MemoryStream();
            using (var create = new ZipArchive(evilBuffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var w = new StreamWriter(create.CreateEntry("../escape.txt").Open());
                w.Write("evil");
            }

            evilBuffer.Position = 0;
            using var evilZip = new ZipArchive(evilBuffer, ZipArchiveMode.Read);
            Assert.Throws<IOException>(() => BundledToolsExtractor.ExtractMissing(evilZip, dir.Path), "ZipSlip must throw");
        });

        runner.Add("Domain/GameProfile validation & GameProfileStore custom CRUD + legacy compatibility", () =>
        {
            new GameProfile().Validate();
            Assert.Throws<IOException>(() => new GameProfile { LookRange = float.NaN }.Validate(), "NaN LookRange must fail");

            var reservedKey = new GameProfile();
            reservedKey.Bindings[0].Key = Keys.W;
            Assert.Throws<IOException>(() => reservedKey.Validate(), "Reserved key W must fail");

            using var dir = new TempTestDirectory("profiles");
            // Simulate legacy mapping-arena.json without DisplayName property
            File.WriteAllText(Path.Combine(dir.Path, "mapping-arena.json"), JsonSerializer.Serialize(new
            {
                Fps = true,
                WheelX = 0.2f,
                WheelY = 0.7f,
                Radius = 0.09f,
                AimX = 0.6f,
                AimY = 0.4f,
                Sensitivity = 1.2f,
                VerticalSensitivity = 1.0f,
                LookRange = 0.2f,
                InvertY = false,
                Bindings = new[] { new { Name = "开火", Key = (int)Keys.LButton, X = 0.9f, Y = 0.5f } }
            }));

            var store = new GameProfileStore(dir.Path);
            var initial = store.ListProfiles();
            Assert.Equal(2, initial.Count);
            Assert.Equal("FPS 默认", initial[0].DisplayName);
            var loadedLegacy = store.Load(initial[0]);
            Assert.Equal(1, loadedLegacy.Bindings.Count);
            Assert.Equal("开火", loadedLegacy.Bindings[0].Name);

            var created = store.Create("自定义方案 A", loadedLegacy);
            Assert.Equal(3, store.ListProfiles().Count);
            var loadedCustom = store.Load(created);
            Assert.Equal("自定义方案 A", loadedCustom.DisplayName);

            var renamed = store.Rename(created, "自定义方案 B", loadedCustom);
            Assert.True(store.ListProfiles().Any(p => p.Id == renamed.Id && p.DisplayName == "自定义方案 B"), "Renamed profile should persist");

            Assert.Throws<IOException>(() => store.Delete(initial[0]), "Built-in profile cannot be deleted");
            store.Delete(renamed);
            Assert.Equal(2, store.ListProfiles().Count);
        });
    }
}
