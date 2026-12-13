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
        ApplicationConfiguration.Initialize();
        using MainForm form = new();
        Application.Run(form);
    }
}
