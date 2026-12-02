using PhoneNotify.Domain;
using PhoneNotify.Domain.Parsers;
using PhoneNotify.Infrastructure.Adb;
using PhoneNotify.Infrastructure.Storage;

namespace PhoneNotify.Application;

internal sealed record MessageSyncBatchResult(
    IReadOnlyList<PhoneMessage> ImportedMessages,
    IReadOnlyList<PhoneMessage> NewLiveMessages,
    IReadOnlyList<string> DeviceStatuses,
    string? RecoveryNotice);

internal sealed class MessageSyncService
{
    private readonly IAdbClient _adb;
    private readonly JsonlMessageStore _store;
    private readonly SmsTextExporter _exporter;
    private readonly object _stateLock = new();

    private readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _initializedNotifications = new(StringComparer.Ordinal);
    private readonly HashSet<string> _importedSms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _importCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _smsCursors = new(StringComparer.Ordinal);
    private readonly long _fallbackStartEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public MessageSyncService(IAdbClient adb, JsonlMessageStore store, SmsTextExporter exporter)
    {
        _adb = adb;
        _store = store;
        _exporter = exporter;
    }

    public async Task<MessageHistoryLoadResult> LoadHistoryAsync(CancellationToken ct = default)
    {
        var result = await _store.LoadAsync(ct).ConfigureAwait(false);
        lock (_stateLock)
        {
            foreach (var message in result.Messages)
            {
                _seenIds.Add(message.Id);
            }
        }

        return result;
    }

    public void RequestFullSmsResync()
    {
        lock (_stateLock)
        {
            _importedSms.Clear();
        }
    }

    public async Task<MessageSyncBatchResult> SyncDevicesAsync(
        IReadOnlyList<string> serials,
        Action<string>? onProgressStatus,
        CancellationToken ct)
    {
        var importedBatch = new List<PhoneMessage>();
        var liveBatch = new List<PhoneMessage>();
        var statuses = new List<string>();
        string? recoveryNotice = null;

        foreach (string serial in serials)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                // 1. One-time full SMS import (persisted in a single batch flush on background thread).
                if (!IsSmsImported(serial))
                {
                    try
                    {
                        onProgressStatus?.Invoke($"{serial}：正在读取全部短信…");
                        string allDump = await _adb.ShellAsync(
                            serial,
                            "content query --uri content://sms --projection _id:address:date:type:body",
                            ct).ConfigureAwait(false);

                        var allSms = SmsDumpParser.Parse(serial, allDump);
                        if (!SmsDumpParser.IsCompleteFullDump(allDump, allSms.Count))
                        {
                            throw new IOException("短信返回格式无法完整解析，未标记为读取成功");
                        }

                        await _exporter.ExportAsync(serial, allSms, ct).ConfigureAwait(false);
                        var (saved, recovered) = await SaveNewMessagesAsync(allSms, ct).ConfigureAwait(false);
                        if (recovered != null)
                        {
                            recoveryNotice = "已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。";
                        }

                        importedBatch.AddRange(allSms);

                        long initialCursor = allSms.Count > 0
                            ? allSms.Max(m => m.Time.ToUnixTimeMilliseconds())
                            : await QueryPhoneEpochMsAsync(serial, ct).ConfigureAwait(false);

                        MarkSmsImported(serial, allSms.Count, initialCursor);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        statuses.Add($"{serial}：全部短信读取失败：{e.Message}");
                    }
                }

                // 2. Notification sync (isolated so failure never blocks SMS).
                string notificationState = "通知监控中";
                try
                {
                    string dump = await _adb.ShellAsync(serial, "dumpsys notification --noredact", ct).ConfigureAwait(false);
                    if (!NotificationDumpParser.HasNotificationSection(dump))
                    {
                        throw new IOException("系统未提供通知列表");
                    }

                    var notifications = NotificationDumpParser.Parse(serial, dump);
                    if (MarkNotificationsInitialized(serial))
                    {
                        AddSeenIds(notifications);
                    }
                    else
                    {
                        var (saved, recovered) = await SaveNewMessagesAsync(notifications, ct).ConfigureAwait(false);
                        if (recovered != null)
                        {
                            recoveryNotice = "已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。";
                        }

                        liveBatch.AddRange(saved);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    notificationState = "通知读取或保存失败：" + e.Message;
                }

                // 3. Incremental SMS inbox sync (isolated so failure never blocks notifications).
                try
                {
                    long cutoff = GetCursor(serial);
                    string query = $"content query --uri content://sms/inbox --projection _id:address:date:body --where 'date>={cutoff}'";
                    string smsDump = await _adb.ShellAsync(serial, query, ct).ConfigureAwait(false);
                    var incoming = SmsDumpParser.Parse(serial, smsDump);

                    var (saved, recovered) = await SaveNewMessagesAsync(incoming, ct).ConfigureAwait(false);
                    if (recovered != null)
                    {
                        recoveryNotice = "已隔离未写完的消息，后续消息可正常保存。残片位于保存目录。";
                    }

                    liveBatch.AddRange(saved);
                    if (incoming.Count > 0)
                    {
                        UpdateCursor(serial, Math.Max(cutoff, incoming.Max(m => m.Time.ToUnixTimeMilliseconds())));
                    }

                    statuses.Add($"{serial}：历史短信 {GetImportCount(serial)} 条；新短信监控中；{notificationState}");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    statuses.Add($"{serial}：新短信读取或保存失败：{e.Message}；{notificationState}");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                statuses.Add($"{serial}：{e.Message}");
            }
        }

        return new MessageSyncBatchResult(importedBatch, liveBatch, statuses, recoveryNotice);
    }

    public async Task<(IReadOnlyList<PhoneMessage> Saved, string? QuarantinedTailPath)> SaveNewMessagesAsync(
        IReadOnlyList<PhoneMessage> candidates,
        CancellationToken ct = default)
    {
        List<PhoneMessage> unseen;
        lock (_stateLock)
        {
            var batchIds = new HashSet<string>(StringComparer.Ordinal);
            unseen = new List<PhoneMessage>(candidates.Count);
            foreach (var item in candidates)
            {
                if (!_seenIds.Contains(item.Id) && batchIds.Add(item.Id))
                {
                    unseen.Add(item);
                }
            }
        }

        if (unseen.Count == 0)
        {
            return ([], null);
        }

        // Persist durably before marking seen so disk errors are retried on the next cycle.
        string? recovered = await _store.AppendBatchAsync(unseen, ct).ConfigureAwait(false);
        AddSeenIds(unseen);
        return (unseen, recovered);
    }

    private async Task<long> QueryPhoneEpochMsAsync(string serial, CancellationToken ct)
    {
        try
        {
            string raw = (await _adb.ShellAsync(serial, "date +%s", ct).ConfigureAwait(false)).Trim();
            if (long.TryParse(raw, out long seconds) && seconds > 1_000_000_000)
            {
                return seconds * 1000L;
            }
        }
        catch (Exception)
        {
        }

        return _fallbackStartEpochMs;
    }

    private bool IsSmsImported(string serial)
    {
        lock (_stateLock) return _importedSms.Contains(serial);
    }

    private void MarkSmsImported(string serial, int count, long initialCursor)
    {
        lock (_stateLock)
        {
            _importedSms.Add(serial);
            _importCounts[serial] = count;
            if (!_smsCursors.ContainsKey(serial))
            {
                _smsCursors[serial] = initialCursor;
            }
        }
    }

    private bool MarkNotificationsInitialized(string serial)
    {
        lock (_stateLock) return _initializedNotifications.Add(serial);
    }

    private long GetCursor(string serial)
    {
        lock (_stateLock) return _smsCursors.GetValueOrDefault(serial, _fallbackStartEpochMs);
    }

    private void UpdateCursor(string serial, long cursor)
    {
        lock (_stateLock) _smsCursors[serial] = cursor;
    }

    private int GetImportCount(string serial)
    {
        lock (_stateLock) return _importCounts.GetValueOrDefault(serial);
    }

    private void AddSeenIds(IEnumerable<PhoneMessage> items)
    {
        lock (_stateLock)
        {
            foreach (var item in items)
            {
                _seenIds.Add(item.Id);
            }
        }
    }
}
