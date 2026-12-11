using System.Net.Http;

namespace Buddy.Core;

/// <summary>
/// One connection pool for every HTTP call of the app (Ollama, trackers, release check): clients made here share it,
/// so short-lived ones do not leave sockets behind, and DNS changes are picked up as pooled connections are recycled.
/// Each client keeps its own timeout; disposing one leaves the pool alone.
/// </summary>
public static class SharedHttp
{
    private static readonly SocketsHttpHandler Handler = new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    public static HttpClient Create(TimeSpan timeout) => new(Handler, disposeHandler: false) { Timeout = timeout };
}
