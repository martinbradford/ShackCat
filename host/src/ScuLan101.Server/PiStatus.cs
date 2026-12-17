using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ScuLan101.Server;

/// <summary>The health of the computer this runs on, and switching it off. Anything it can't read is null.</summary>
internal sealed class PiStatus : BackgroundService
{
    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _busyInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _commandLimit = TimeSpan.FromSeconds(5);

    private int? _powerFlags;
    private double _busy = double.NaN;
    private volatile bool _canShutDown;

    public bool CanShutDown => _canShutDown;

    public object Describe()
    {
        (double? memory, double? disk) = (MemoryUsed(), DiskUsed());
        double busy = Volatile.Read(ref _busy);
        return new
        {
            temperature = ReadNumber("/sys/class/thermal/thermal_zone0/temp") / 1000,
            load = double.IsNaN(busy) ? (double?)null : busy,
            memory,
            disk,
            upSeconds = Environment.TickCount64 / 1000,

            // Bits 0 and 16: the supply voltage is too low now, or has been since it started.
            lowVoltage = _powerFlags is int flags ? (flags & 0x1) != 0 : (bool?)null,
            lowVoltageBefore = _powerFlags is int earlier ? (earlier & 0x10000) != 0 : (bool?)null,
            canShutDown = CanShutDown,
        };
    }

    /// <summary>Returns null once the Pi has agreed to shut down, or the reason it didn't.</summary>
    public static async Task<string?> ShutDownAsync()
    {
        (int code, string output) = await RunAsync("systemctl", ["--no-ask-password", "poweroff"]);
        return code == 0 ? null : $"the Pi refused: {output.Trim()}";
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.WhenAll(WatchBusyAsync(stoppingToken), WatchPowerAsync(stoppingToken));
    }

    /// <summary>
    /// Measures how much of the time all the processor cores were busy. The system's load average
    /// isn't that: it counts waiting tasks at instants 5 s apart, so this server's regular work,
    /// every few milliseconds, makes it wander up and down.
    /// </summary>
    private async Task WatchBusyAsync(CancellationToken stoppingToken)
    {
        (double idle, double total)? before = ReadProcessorTimes();
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(_busyInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            (double idle, double total)? now = ReadProcessorTimes();
            bool known = before is not null && now is not null && now.Value.total > before.Value.total;
            Volatile.Write(ref _busy, known
                ? Math.Clamp(100 * (1 - ((now!.Value.idle - before!.Value.idle) / (now.Value.total - before.Value.total))), 0, 100)
                : double.NaN);
            before = now;
        }
    }

    private static (double Idle, double Total)? ReadProcessorTimes()
    {
        try
        {
            // user, nice, system, idle, waiting for the disk, interrupts (two kinds), stolen
            double[] times = [.. File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1).Take(8).Select(text => double.Parse(text, CultureInfo.InvariantCulture))];
            return (times[3] + times[4], times.Sum());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException
            or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private async Task WatchPowerAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            (int code, string output) = await RunAsync("vcgencmd", ["get_throttled"]);
            string flags = output.Trim().Split("0x")[^1];
            _powerFlags = code == 0 && int.TryParse(flags, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value)
                ? value
                : null;
            (code, output) = await RunAsync("busctl", ["call", "org.freedesktop.login1", "/org/freedesktop/login1",
                "org.freedesktop.login1.Manager", "CanPowerOff"]);
            _canShutDown = code == 0 && output.Contains("\"yes\"", StringComparison.Ordinal);
            await Task.Delay(_checkInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static double? ReadNumber(string path)
    {
        try
        {
            return double.Parse(File.ReadAllText(path).Split(' ')[0], CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static double? MemoryUsed()
    {
        try
        {
            Dictionary<string, double> lines = File.ReadLines("/proc/meminfo").Take(5)
                .Select(line => line.Split([':', ' '], StringSplitOptions.RemoveEmptyEntries))
                .ToDictionary(parts => parts[0], parts => double.Parse(parts[1], CultureInfo.InvariantCulture));
            return 100 * (1 - (lines["MemAvailable"] / lines["MemTotal"]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static double? DiskUsed()
    {
        try
        {
            DriveInfo drive = new(Path.GetPathRoot(AppContext.BaseDirectory)!);
            return 100 * (1 - ((double)drive.AvailableFreeSpace / drive.TotalSize));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string program, string[] arguments)
    {
        ProcessStartInfo start = new(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        try
        {
            using Process process = Process.Start(start) ?? throw new Win32Exception();
            using CancellationTokenSource limit = new(_commandLimit);
            try
            {
                Task<string> errors = process.StandardError.ReadToEndAsync(limit.Token);
                string output = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return (process.ExitCode, output + await errors);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                return (-1, "no answer");
            }
        }
        catch (Win32Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
