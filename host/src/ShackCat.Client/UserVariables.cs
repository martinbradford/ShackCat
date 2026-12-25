using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ShackCat.Client;

/// <summary>
/// Saves this Windows user's environment variables without holding up the program.
/// </summary>
/// <remarks>
/// .NET announces every single change to all open programs, and waits for each of them to answer.
/// That took up to 8 seconds for one variable on a PC with some slow programs open, and the
/// window froze meanwhile. Here the values are stored at once, and one announcement for all of
/// them follows on a thread of its own. Windows Explorer needs it, to give the new values to the
/// programs that it starts.
/// </remarks>
internal static partial class UserVariables
{
    private const int SettingChange = 0x1A;
    private const int AbortIfHung = 2;
    private const uint AnswerMs = 1000;
    private const nint Everyone = 0xFFFF;

    private static readonly TimeSpan _finishLimit = TimeSpan.FromSeconds(3);
    private static readonly Lock _lock = new();
    private static readonly ManualResetEventSlim _done = new(true);
    private static bool _due;

    /// <summary>Stores a value for programs started from now on, and for this one.</summary>
    public static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        using RegistryKey variables = Registry.CurrentUser.CreateSubKey("Environment");
        variables.SetValue(name, value);
    }

    /// <summary>Tells other programs about the changes, without waiting for them.</summary>
    public static void Announce()
    {
        lock (_lock)
        {
            _due = true;
            if (!_done.IsSet)
            {
                return;
            }

            _done.Reset();
        }

        new Thread(AnnounceWhileDue) { IsBackground = true, Name = "Settings announcer" }.Start();
    }

    /// <summary>
    /// Call before the program ends, once its windows are gone: Explorer needs a moment to hear of
    /// the last changes. Programs that take longer to answer aren't worth waiting for.
    /// </summary>
    public static void FinishAnnouncing()
    {
        _done.Wait(_finishLimit);
    }

    private static void AnnounceWhileDue()
    {
        while (true)
        {
            lock (_lock)
            {
                if (!_due)
                {
                    _done.Set();
                    return;
                }

                _due = false;
            }

            // Explorer first, in case the client is started again at once.
            foreach (nint window in (nint[])[FindWindow("Shell_TrayWnd", null), GetShellWindow(), Everyone])
            {
                if (window != 0)
                {
                    _ = SendMessageTimeout(window, SettingChange, 0, "Environment", AbortIfHung, AnswerMs, out _);
                }
            }
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string className, string? title);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, int message, nint first, string second, int flags, uint milliseconds, out nint result);
}
