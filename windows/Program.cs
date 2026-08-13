using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace QuotaBlocks;

internal static class Program
{
    private const string MutexName = "QuotaBlocks.SingleInstance";
    private const string ActivationEventName = "QuotaBlocks.Activate";
    internal static string? QaMode { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--probe")) return Probe();
        var probeFileIndex = Array.IndexOf(args, "--probe-milestones");
        if (probeFileIndex >= 0 && probeFileIndex + 1 < args.Length) return ProbeMilestones(args[probeFileIndex + 1]);
        QaMode = args.Contains("--qa-pin") ? "pin"
            : args.Contains("--qa-scroll") ? "scroll"
            : args.Contains("--qa-second") ? "second"
            : args.Contains("--qa-detail") ? "detail"
            : args.Contains("--qa-overview") ? "overview" : null;

        using var activationEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            ActivationEventName);
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            activationEvent.Set();
            return 0;
        }

        Application.ThreadException += (_, e) => Log.Error($"UI exception: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"fatal: {e.ExceptionObject}");

        ApplicationConfiguration.Initialize();
        using var overlay = new OverlayForm();
        RegisteredWaitHandle? activationRegistration = null;
        overlay.Shown += (_, _) =>
        {
            activationRegistration = ThreadPool.RegisterWaitForSingleObject(
                activationEvent,
                (_, timedOut) =>
                {
                    if (timedOut || overlay.IsDisposed) return;
                    try { overlay.BeginInvoke(overlay.OpenDetails); }
                    catch (InvalidOperationException) when (overlay.IsDisposed || !overlay.IsHandleCreated) { }
                },
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: false);
        };
        Application.Run(overlay);
        activationRegistration?.Unregister(null);
        return 0;
    }

    /// <summary>Headless Codex quota read, for checking the data path without the UI.</summary>
    private static int Probe()
    {
        AttachConsole(-1);
        Console.OutputEncoding = Encoding.UTF8;

        Report("Codex", () => CodexQuotaService.FetchAsync(CancellationToken.None));
        Console.WriteLine($"  executable: {CodexQuotaService.LocateExecutable() ?? "not found"}");
        return 0;

        static void Report(string name, Func<Task<QuotaSnapshot>> fetch)
        {
            Console.WriteLine($"== {name} ==");
            try
            {
                var snapshot = fetch().GetAwaiter().GetResult();
                Write("weekly", snapshot.Weekly);
                if (snapshot.Session is { } session) Write("session", session);
                if (snapshot.Extra is { } extra) Write(snapshot.ExtraLabel ?? "extra", extra);
                if (snapshot.Source is { } source)
                {
                    var sampled = snapshot.SourceSampledAt is { } at ? $" (sampled {at:yyyy-MM-dd HH:mm})" : "";
                    Console.WriteLine($"  source: {source}{sampled}");
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"  FAILED: {e.Message}");
            }
        }

        static void Write(string label, QuotaWindow window) => Console.WriteLine(
            $"  {label,-8} remaining {window.RemainingPercent,3}%  blocks {window.FilledBlockCount}/5  " +
            $"resets {(window.ResetsAt is { } r ? r.ToString("yyyy-MM-dd HH:mm") : "—")}");
    }

    private static int ProbeMilestones(string outputPath)
    {
        try
        {
            var snapshot = CodexMilestoneService.FetchAsync(CancellationToken.None).GetAwaiter().GetResult();
            File.WriteAllText(outputPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            return snapshot.Conversations.Count > 0 ? 0 : 2;
        }
        catch (Exception e)
        {
            File.WriteAllText(outputPath, e.ToString(), Encoding.UTF8);
            return 1;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);
}
