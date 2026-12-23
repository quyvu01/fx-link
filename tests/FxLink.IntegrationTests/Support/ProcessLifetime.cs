namespace FxLink.IntegrationTests.Support;

// Containers are shared by every test in the run, so nothing owns them: they are removed when the process exits.
internal static class ProcessLifetime
{
    private static readonly List<IAsyncDisposable> Resources = [];
    private static bool _hooked;

    public static void Dispose(IAsyncDisposable resource)
    {
        lock (Resources)
        {
            Resources.Add(resource);
            if (_hooked) return;
            _hooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                foreach (var r in Resources) r.DisposeAsync().AsTask().GetAwaiter().GetResult();
            };
        }
    }
}
