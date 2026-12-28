using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhoneNotify.Application;
using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Runtime;
using PhoneNotify.Infrastructure.Scrcpy;
using PhoneNotify.Infrastructure.Storage;
using PhoneNotify.Tests.Fakes;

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

        runner.Add("Parsers/StreamLogParser, ScrcpyPacketEncoder full protocol & StreamArguments audio/FPS", async () =>
        {
            Assert.Equal(0, StreamLogParser.ParseOrientation("INFO: Texture (D3D11VA): 1088x2400"));
            Assert.Equal(1, StreamLogParser.ParseOrientation("INFO: Texture (D3D11VA): 2400x1088"));
            Assert.Equal(1, StreamLogParser.ParseOrientation("INFO: Texture: 2400x1080"));
            Assert.Equal(-1, StreamLogParser.ParseOrientation("INFO: unrelated: 1080x2400"));
            Assert.Equal(-1, StreamLogParser.ParseOrientation("INFO: Texture: 0x2400"));

            var audioArgs = ScrcpyVideoProcess.BuildArguments(
                "usb",
                new Size(1080, 2400),
                new EmulatorStreamOptions(
                    AudioEnabled: true,
                    AudioCodec: "raw",
                    AudioBufferMs: 15,
                    MaxFps: 120,
                    MaxVideoSize: 1600,
                    VideoBitrateMbps: 12,
                    VideoCodec: "h264",
                    LowLatencyEncoder: true));
            Assert.True(audioArgs.Contains("--window-borderless") &&
                        audioArgs.Contains("--display-id=0") &&
                        audioArgs.Contains("--window-width=720") &&
                        audioArgs.Contains("--window-height=1600") &&
                        audioArgs.Contains("--max-size=1600") &&
                        audioArgs.Contains("--no-mipmaps") &&
                        audioArgs.Contains("--video-buffer=0") &&
                        audioArgs.Contains("--video-codec-options=low-latency=1,priority=0") &&
                        audioArgs.Contains("--window-x=-32000") &&
                        audioArgs.Contains("--window-y=-32000") &&
                        audioArgs.Contains("--serial=usb") &&
                        audioArgs.Contains("--audio-codec=raw") &&
                        audioArgs.Contains("--audio-buffer=15") &&
                        audioArgs.Contains("--audio-output-buffer=5") &&
                        !audioArgs.Contains("--no-audio") &&
                        audioArgs.Contains("--max-fps=120") &&
                        audioArgs.Contains("--video-bit-rate=12M") &&
                        audioArgs.Contains("--video-codec=h264"), "Low-latency RAW audio & video stream args missing required flags");

            // Verify CoalesceWriteBatch merges consecutive Move packets for the same pointerId without dropping Down/Up
            var rawBurst = new List<ScrcpyControlChannel.WriteItem>
            {
                new(ScrcpyPacketEncoder.Touch(2, TouchAction.Down, 500, 500, 2400, 1080), null),
                new(ScrcpyPacketEncoder.Touch(2, TouchAction.Move, 510, 500, 2400, 1080), null),
                new(ScrcpyPacketEncoder.Touch(1, TouchAction.Move, 200, 800, 2400, 1080), null),
                new(ScrcpyPacketEncoder.Touch(2, TouchAction.Move, 525, 505, 2400, 1080), null),
                new(ScrcpyPacketEncoder.Touch(2, TouchAction.Move, 540, 510, 2400, 1080), null),
                new(ScrcpyPacketEncoder.Touch(2, TouchAction.Up, 540, 510, 2400, 1080), null)
            };
            var coalesced = ScrcpyControlChannel.CoalesceWriteBatch(rawBurst);
            Assert.Equal(4, coalesced.Count, "3 consecutive Moves for pointer 2 must coalesce into 1 while keeping Down, pointer 1 Move, and Up");
            Assert.Equal((byte)TouchAction.Down, coalesced[0].Payload[1]);
            Assert.Equal((byte)TouchAction.Move, coalesced[1].Payload[1]);
            Assert.Equal(540, BinaryPrimitives.ReadInt32BigEndian(coalesced[1].Payload.AsSpan(10)));
            Assert.Equal(1L, BinaryPrimitives.ReadInt64BigEndian(coalesced[2].Payload.AsSpan(2)));
            Assert.Equal((byte)TouchAction.Up, coalesced[3].Payload[1]);

            var mutedArgs = ScrcpyVideoProcess.BuildArguments("usb", default, new EmulatorStreamOptions(AudioEnabled: false));
            Assert.True(mutedArgs.Contains("--no-audio"), "Muted stream must pass --no-audio");

            byte[] touch = ScrcpyPacketEncoder.Touch(7, TouchAction.Down, 100, 200, 2400, 1080);
            Assert.Equal(32, touch.Length);
            Assert.Equal((byte)2, touch[0]);
            Assert.Equal(7L, BinaryPrimitives.ReadInt64BigEndian(touch.AsSpan(2)));

            byte[] key = ScrcpyPacketEncoder.Keycode(TouchAction.Down, AndroidKeycodes.Home, 0, AndroidKeycodes.MetaCtrlOn);
            Assert.Equal(14, key.Length);
            Assert.Equal((byte)0, key[0]);
            Assert.Equal(AndroidKeycodes.Home, BinaryPrimitives.ReadInt32BigEndian(key.AsSpan(2)));
            Assert.Equal(AndroidKeycodes.MetaCtrlOn, BinaryPrimitives.ReadInt32BigEndian(key.AsSpan(10)));

            byte[] scroll = ScrcpyPacketEncoder.Scroll(500, 600, 1080, 2400, 0f, -0.5f);
            Assert.Equal(21, scroll.Length);
            Assert.Equal((byte)3, scroll[0]);
            Assert.Equal((short)-16384, BinaryPrimitives.ReadInt16BigEndian(scroll.AsSpan(15)));

            // Multi-chunk UTF-8 rune-safe text splitting (> 300 bytes of 3-byte Chinese characters)
            string longChinese = new string('中', 120); // 360 UTF-8 bytes -> must split cleanly into 300 + 60 without broken runes
            var chunks = ScrcpyPacketEncoder.TextChunks(longChinese);
            Assert.Equal(2, chunks.Count);
            Assert.Equal(305, chunks[0].Length);
            Assert.Equal(65, chunks[1].Length);

            byte[] clip = ScrcpyPacketEncoder.SetClipboard("测试剪贴板中文粘贴", paste: true, sequence: 99);
            Assert.Equal((byte)9, clip[0]);
            Assert.Equal(99L, BinaryPrimitives.ReadInt64BigEndian(clip.AsSpan(1)));
            Assert.Equal((byte)1, clip[9]);
            int clipLen = BinaryPrimitives.ReadInt32BigEndian(clip.AsSpan(10));
            Assert.Equal("测试剪贴板中文粘贴", Encoding.UTF8.GetString(clip.AsSpan(14, clipLen)));

            // Verify DeviceMessage framing parser (TYPE_CLIPBOARD = 0, TYPE_ACK_CLIPBOARD = 1, TYPE_UHID_OUTPUT = 2)
            using var deviceStream = new MemoryStream();
            byte[] phoneClipBytes = Encoding.UTF8.GetBytes("来自手机的复制内容");
            deviceStream.WriteByte(ScrcpyPacketEncoder.DeviceMsgClipboard);
            var lenBytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(lenBytes, phoneClipBytes.Length);
            deviceStream.Write(lenBytes);
            deviceStream.Write(phoneClipBytes);
            // Append an ACK_CLIPBOARD (9 bytes) + UHID_OUTPUT (5 + 3 bytes)
            deviceStream.Write([ScrcpyPacketEncoder.DeviceMsgAckClipboard, 0, 0, 0, 0, 0, 0, 0, 7]);
            deviceStream.Write([ScrcpyPacketEncoder.DeviceMsgUhidOutput, 0, 1, 0, 3, 0xAA, 0xBB, 0xCC]);
            deviceStream.Position = 0;

            string? receivedClipboard = null;
            Assert.True(await ScrcpyControlChannel.ReadSingleDeviceMessageAsync(deviceStream, s => receivedClipboard = s));
            Assert.Equal("来自手机的复制内容", receivedClipboard);
            Assert.True(await ScrcpyControlChannel.ReadSingleDeviceMessageAsync(deviceStream, null));
            Assert.True(await ScrcpyControlChannel.ReadSingleDeviceMessageAsync(deviceStream, null));
            Assert.False(await ScrcpyControlChannel.ReadSingleDeviceMessageAsync(deviceStream, null));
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

        runner.Add("Domain/GameProfile v2 extended widgets, 30+ bindings, EmulatorSettingsStore & legacy compatibility", () =>
        {
            new GameProfile().Validate();
            Assert.Throws<IOException>(() => new GameProfile { LookRange = float.NaN }.Validate(), "NaN LookRange must fail");

            var conflictWithWheel = new GameProfile();
            conflictWithWheel.Bindings[0].Key = Keys.W;
            Assert.Throws<IOException>(() => conflictWithWheel.Validate(), "Key W must conflict while WASD wheel is enabled");

            // Disabling joystick must immediately free WASD for normal skill bindings!
            conflictWithWheel.WheelEnabled = false;
            conflictWithWheel.Validate();

            // Support 24+ bindings including mouse side buttons, WheelUp/WheelDown, TurboTap, Swipe, FreeLook
            var richProfile = new GameProfile { Bindings = [] };
            var keysToBind = new[]
            {
                Keys.LButton, Keys.RButton, Keys.MButton, Keys.XButton1, Keys.XButton2,
                GameKeys.WheelUp, GameKeys.WheelDown,
                Keys.Q, Keys.E, Keys.R, Keys.F, Keys.G, Keys.Z, Keys.X, Keys.C, Keys.V, Keys.B,
                Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.Tab, Keys.Space
            };
            for (int i = 0; i < keysToBind.Length; i++)
            {
                richProfile.Bindings.Add(new TouchBinding
                {
                    Name = "键位" + i,
                    Key = keysToBind[i],
                    X = 0.1f + (i % 8) * 0.1f,
                    Y = 0.2f + (i / 8) * 0.2f,
                    Kind = i == 7 ? TouchBindingKind.TurboTap : i == 8 ? TouchBindingKind.Swipe : i == 15 ? TouchBindingKind.FreeLook : TouchBindingKind.Tap,
                    TurboCps = 20,
                    EndX = 0.5f,
                    EndY = 0.3f,
                    SwipeDurationMs = 120,
                    FreeLookSensitivity = 1.25f
                });
            }
            richProfile.Validate();

            using var dir = new TempTestDirectory("profiles");

            // EmulatorSettingsStore roundtrip & clamping
            var settingsStore = new EmulatorSettingsStore(Path.Combine(dir.Path, "emulator-settings.json"));
            var defaultSettings = settingsStore.Load();
            Assert.True(defaultSettings.AudioEnabled, "Audio forwarding should default to enabled");
            Assert.False(defaultSettings.AdbUseLibUsb, "AdbUseLibUsb MUST default to false (ADB_LIBUSB=0 native WinUSB) on Windows 11");
            Assert.Equal(5037, defaultSettings.AdbServerPort);
            defaultSettings.MaxFps = 120;
            defaultSettings.VideoBitrateMbps = 32;
            defaultSettings.KeyHintOpacityPercent = 999; // clamped to 85
            defaultSettings.AdbServerPort = 15037;
            settingsStore.Save(defaultSettings);
            var reloadedSettings = settingsStore.Load();
            Assert.Equal(120, reloadedSettings.MaxFps);
            Assert.Equal(32, reloadedSettings.VideoBitrateMbps);
            Assert.Equal(85, reloadedSettings.KeyHintOpacityPercent);
            Assert.Equal(15037, reloadedSettings.AdbServerPort);

            // Simulate legacy mapping-arena.json without DisplayName or new fields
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
            Assert.Equal(3, initial.Count);
            Assert.Equal("default", initial[0].Id);
            Assert.Equal("Default 默认", initial[0].DisplayName);
            Assert.Equal("FPS 默认", initial[1].DisplayName);

            // Default profile automatically seeds from existing mapping-arena.json when mapping-default.json does not exist yet
            var seededDefault = store.Load(initial[0]);
            Assert.Equal(1, seededDefault.Bindings.Count);
            Assert.Equal("开火", seededDefault.Bindings[0].Name);

            var loadedLegacy = store.Load(initial[1]);
            Assert.Equal(1, loadedLegacy.Bindings.Count);
            Assert.Equal("开火", loadedLegacy.Bindings[0].Name);
            Assert.Equal(CameraControlMode.FpsLocked, loadedLegacy.EffectiveCameraMode);

            var created = store.Create("自定义方案 A", loadedLegacy);
            Assert.Equal(4, store.ListProfiles().Count);
            var loadedCustom = store.Load(created);
            Assert.Equal("自定义方案 A", loadedCustom.DisplayName);

            // SaveAsDefault writes mapping-default.json directly
            loadedCustom.WheelX = 0.24f;
            var savedDef = store.SaveAsDefault(loadedCustom);
            Assert.Equal("default", savedDef.Id);
            Assert.True(File.Exists(Path.Combine(dir.Path, "mapping-default.json")));
            Assert.True(Math.Abs(store.Load(savedDef).WheelX - 0.24f) < 0.001f);

            var renamed = store.Rename(created, "自定义方案 B", loadedCustom);
            Assert.True(store.ListProfiles().Any(p => p.Id == renamed.Id && p.DisplayName == "自定义方案 B"), "Renamed profile should persist");

            Assert.Throws<IOException>(() => store.Delete(initial[0]), "Built-in default profile cannot be deleted");
            Assert.Throws<IOException>(() => store.Delete(initial[1]), "Built-in arena profile cannot be deleted");
            store.Delete(renamed);
            Assert.Equal(3, store.ListProfiles().Count);
        });

        runner.Add("Updater & AdbDoctor/GitHub Release version check, SHA-256 verification & Win11 WinUSB block diagnosis", async () =>
        {
            Assert.True(AppUpdateService.TryParseReleaseTag("v2.0.5", out var v205) && v205 == new Version(2, 0, 5));
            Assert.True(AppUpdateService.TryParseReleaseTag("V2.1.0-beta1", out var v210) && v210 == new Version(2, 1, 0));

            // Build synthetic >= 64KB valid PE ('MZ') installer payload & matching SHA256SUMS.txt
            byte[] fakeExeBytes = new byte[70 * 1024];
            fakeExeBytes[0] = (byte)'M';
            fakeExeBytes[1] = (byte)'Z';
            for (int i = 2; i < fakeExeBytes.Length; i++) fakeExeBytes[i] = (byte)(i % 251);
            string expectedHash = Convert.ToHexString(SHA256.HashData(fakeExeBytes)).ToLowerInvariant();
            string sumsContent = $"{expectedHash}  BluePhoneNotify-Setup-v2.0.5-win-x64.exe\n";

            string releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v2.0.5",
                name = "BluePhoneNotify v2.0.5",
                body = "### Fixes\n- ADB Doctor & Auto Updater",
                html_url = "https://github.com/chunlan1995/BluePhoneNotify/releases/tag/v2.0.5",
                published_at = "2026-12-28T06:00:00Z",
                assets = new object[]
                {
                    new
                    {
                        name = "BluePhoneNotify-Setup-v2.0.5-win-x64.exe",
                        browser_download_url = "https://example.test/BluePhoneNotify-Setup-v2.0.5-win-x64.exe",
                        size = fakeExeBytes.Length
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        browser_download_url = "https://example.test/SHA256SUMS.txt",
                        size = sumsContent.Length
                    }
                }
            });

            bool corruptHash = false;
            using var handler = new StubHttpHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url == AppUpdateService.LatestApiUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    };
                }

                if (url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(fakeExeBytes)
                    };
                }

                if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    string body = corruptHash
                        ? new string('0', 64) + "  BluePhoneNotify-Setup-v2.0.5-win-x64.exe\n"
                        : sumsContent;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "text/plain")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var updaterOld = new AppUpdateService(new Version(2, 0, 4), handler);
            var checkNew = await updaterOld.CheckForUpdateAsync();
            Assert.True(checkNew.HasNewVersion, "v2.0.4 must detect v2.0.5 as a newer release");
            Assert.Equal("BluePhoneNotify-Setup-v2.0.5-win-x64.exe", checkNew.LatestRelease!.SetupExeFileName);

            var updaterSame = new AppUpdateService(new Version(2, 0, 5), handler);
            Assert.False((await updaterSame.CheckForUpdateAsync()).HasNewVersion, "Same version must report up-to-date");

            string downloaded = await updaterOld.DownloadAndVerifyInstallerAsync(checkNew.LatestRelease!);
            Assert.True(File.Exists(downloaded), "Verified installer must exist on disk");
            File.Delete(downloaded);

            corruptHash = true;
            await Assert.ThrowsAsync<IOException>(
                () => updaterOld.DownloadAndVerifyInstallerAsync(checkNew.LatestRelease!),
                "Corrupted SHA-256 checksum must reject update package");

            // Verify AdbDoctorService detects Win11 hardware WinUSB present + 0 ADB devices blockage
            using var docDir = new TempTestDirectory("adb-doc");
            var paths = new AppPaths(docDir.Path);
            Directory.CreateDirectory(paths.PlatformToolsDirectory);
            File.WriteAllText(paths.AdbExecutablePath, "stub");
            File.WriteAllText(Path.Combine(paths.PlatformToolsDirectory, "AdbWinApi.dll"), "stub");
            File.WriteAllText(Path.Combine(paths.PlatformToolsDirectory, "AdbWinUsbApi.dll"), "stub");

            var fakeState = new FakeScenarioState { ConnectedSerials = [] };
            var fakeAdb = new FakeAdbClient(fakeState);
            var doctor = new AdbDoctorService(
                fakeAdb,
                paths,
                new BundledToolsExtractor(paths),
                usbInterfaceProbeOverride: () => ["小米 Xiaomi (VID_2717&PID_FF48) · WinUSB ADB 接口就绪"]);

            var report = await doctor.RunDiagnosticsAsync();
            Assert.True(report.HasErrors, "Hardware WinUSB present + 0 adb devices must flag blockage error");
            Assert.True(report.Items.Any(i => i.Severity == AdbCheckSeverity.Error && i.Summary.Contains("被阻塞")),
                "Doctor report must explain ADB daemon blockage clearly");

            // Verify real loopback ADB TCP Smart-Socket Multiplexer (host:version & host:devices-l) + non-destructive shared daemon attach!
            using var mockAdbDaemon = new TcpListener(IPAddress.Loopback, 0);
            mockAdbDaemon.Start();
            int sharedPort = ((IPEndPoint)mockAdbDaemon.LocalEndpoint).Port;
            using var daemonCts = new CancellationTokenSource();
            var daemonTask = Task.Run(async () =>
            {
                while (!daemonCts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await mockAdbDaemon.AcceptTcpClientAsync(daemonCts.Token); }
                    catch { break; }
                    using (client)
                    {
                        var s = client.GetStream();
                        byte[] lenHdr = new byte[4];
                        await s.ReadExactlyAsync(lenHdr, daemonCts.Token);
                        int reqLen = Convert.ToInt32(Encoding.ASCII.GetString(lenHdr), 16);
                        byte[] reqBuf = new byte[reqLen];
                        await s.ReadExactlyAsync(reqBuf, daemonCts.Token);
                        string svc = Encoding.UTF8.GetString(reqBuf);

                        string replyBody = svc == "host:version"
                            ? "0029"
                            : "shared-usb-1           device product:popsicle model:Xiaomi_17_Pro_Max transport_id:1\n";
                        byte[] bodyBytes = Encoding.UTF8.GetBytes(replyBody);
                        byte[] frame = Encoding.ASCII.GetBytes("OKAY" + bodyBytes.Length.ToString("x4"));
                        await s.WriteAsync(frame, daemonCts.Token);
                        await s.WriteAsync(bodyBytes, daemonCts.Token);
                    }
                }
            });

            try
            {
                int? protoVer = await AdbEndpointResolver.ProbeAdbDaemonVersionAsync(sharedPort);
                Assert.Equal(41, protoVer, "Smart-socket host:version must decode 0x0029 -> protocol v41");

                var (sockOk, devPayload) = await AdbEndpointResolver.TryQuerySmartSocketAsync(sharedPort, "host:devices-l");
                Assert.True(sockOk, "Smart-socket host:devices-l must succeed without spawning adb.exe");
                var parsedShared = AdbDeviceListParser.Parse(devPayload);
                Assert.Equal("shared-usb-1", parsedShared.AuthorizedUsbSerials.Single());
                Assert.Equal("Xiaomi 17 Pro Max", parsedShared.Entries[0].EffectiveName);

                // Verify AttachAndReuseExistingAdbAsync never sends kill-server when sharing another project's ADB daemon
                fakeState.ConnectedSerials = ["shared-usb-1"];
                fakeAdb.CurrentEndpoint = new ActiveAdbEndpoint(
                    Port: sharedPort,
                    ClientExecutablePath: @"C:\ExternalSdk\platform-tools\adb.exe",
                    DaemonPid: 9999,
                    DaemonExecutablePath: @"C:\ExternalSdk\platform-tools\adb.exe",
                    IsDaemonListening: true,
                    IsExternalSharedDaemon: true,
                    ProtocolVersion: 41);

                var sharedReport = await doctor.RunDiagnosticsAsync();
                Assert.True(sharedReport.IsSharingExternalDaemon, "Doctor must recognize external shared ADB daemon");
                Assert.False(sharedReport.HasExternalConflictingAdb, "Shared external ADB daemon must be treated as cooperative, not conflict");

                var attachRes = await doctor.AttachAndReuseExistingAdbAsync(stopActiveStream: null);
                Assert.True(attachRes.Success && attachRes.IsSharedExternal);
                Assert.False(fakeState.SnapshotCalls().Any(c => c.Contains("kill-server")),
                    "Attaching to shared external ADB MUST NEVER invoke kill-server!");
            }
            finally
            {
                daemonCts.Cancel();
                mockAdbDaemon.Stop();
                try { await daemonTask; } catch { }
            }
        });
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
