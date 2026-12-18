using System.Diagnostics;
using System.Runtime;

namespace ScuLan101.Client;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        using Process self = Process.GetCurrentProcess();
        self.PriorityClass = ProcessPriorityClass.High;
        AudioPriority.PreventThrottling();

        // The default of one thread per processor is made up slowly when they are all busy.
        ThreadPool.GetMinThreads(out int workers, out int completions);
        ThreadPool.SetMinThreads(Math.Max(workers, 32), Math.Max(completions, 32));
        ApplicationConfiguration.Initialize();
        using MainForm form = new(new ClientProfiles(ClientProfiles.DefaultPath));
        Application.Run(form);
    }
}
