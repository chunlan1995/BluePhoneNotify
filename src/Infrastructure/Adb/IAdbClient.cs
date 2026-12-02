using System.Diagnostics;

namespace PhoneNotify.Infrastructure.Adb;

internal sealed record AdbDevicesResult(IReadOnlyList<string> UsbSerials, bool HasUnauthorized);

internal sealed record AdbRawResult(int ExitCode, string StandardOutput, string StandardError);

internal interface IAdbClient
{
    string ExecutablePath { get; }

    Task<AdbDevicesResult> ListUsbDevicesAsync(CancellationToken ct = default);
    Task<string> GetSingleUsbDeviceAsync(CancellationToken ct = default);

    Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<string> RunForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<AdbRawResult> RunRawForDeviceAsync(string serial, IReadOnlyList<string> args, CancellationToken ct = default, TimeSpan? timeout = null);
    Task<string> ShellAsync(string serial, string command, CancellationToken ct = default, TimeSpan? timeout = null);

    Task ExecOutToStreamAsync(string serial, IReadOnlyList<string> commandArgs, Stream destination, CancellationToken ct = default, TimeSpan? timeout = null);
    Process StartProcess(params string[] args);
}
