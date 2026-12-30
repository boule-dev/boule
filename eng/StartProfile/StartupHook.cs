using System.Diagnostics.Tracing;

/// <summary>
/// In a program that is started with DOTNET_STARTUP_HOOKS: writes a line for each method that .NET compiles, with its token, class and name, to the file that START_PROFILE names.
/// </summary>
class StartupHook
{
    static Listener listener;

    public static void Initialize()
    {
        listener = new();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => listener.Save();
    }

    class Listener : EventListener
    {
        const EventKeywords Jit = (EventKeywords)0x10;
        readonly List<string> methods = [];

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, EventLevel.Verbose, Jit);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName.StartsWith("MethodLoadVerbose"))
                lock (methods)
                    methods.Add($"{Convert.ToUInt32(e.Payload[4]):x}\t{e.Payload[6]}\t{e.Payload[7]}");
        }

        public void Save()
        {
            lock (methods)
                File.WriteAllLines(Environment.GetEnvironmentVariable("START_PROFILE"), methods);
        }
    }
}
