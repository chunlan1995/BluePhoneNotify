using System.Diagnostics;
using PhoneNotify.Domain.Parsers;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed record AdbDevicesResult(IReadOnlyList<string> UsbSerials, bool HasUnauthorized);

internal sealed record AdbRawResult(int ExitCode, string StandardOutput, string StandardError);

internal interface IAdbClient
{
    string ExecutablePath { get; }
    string ServerHost { get; set; }
    int ServerPort { get; set; }
    bool UseLibUsb { get; set; }
    bool PreferSharedAdb { get; set; }
    ActiveAdbEndpoint? CurrentEndpoint { get; }

    Task<ActiveAdbEndpoint> RefreshEndpointAsync(CancellationToken ct = default);
    Task<AdbDevicesSnapshot> ScanDevicesAsync(bool recoverOffline = false, CancellationToken ct = default);
    Task<string> ResolveTargetDeviceAsync(string? preferredSerial = null, CancellationToken ct = default);
    Task<AdbDevicesResult> ListUsbDevicesAsync(CancellationToken ct = default);
    Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default);

    Task<AdbRawResult> RunRawAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);

    Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<string> RunForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<AdbRawResult> RunRawForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<string> ShellAsync(string serial, string command, CancellationToken ct = default, TimeSpan? timeout = null);

    Task ExecOutToStreamAsync(string serial, IReadOnlyList<string> commandArgs, Stream destination, CancellationToken ct = default, TimeSpan? timeout = null);
    Process StartProcess(params string[] args);
}
