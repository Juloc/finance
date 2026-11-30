using System.Net;
using System.Net.Sockets;

namespace Finance.Tests;

/// <summary>A listener on a port the system gave out, never a guessed one: a guess ran into a port that was taken and made a test fail by chance.</summary>
internal static class FreePort
{
    /// <summary>Starts an <see cref="HttpListener"/> on 127.0.0.1 on a free port (asked of the system, tried again when somebody takes it in between) and answers it with the port.</summary>
    public static (HttpListener Listener, int Port) Listen()
    {
        for (var attempt = 0; ; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { listener.Start(); return (listener, port); }
            catch (HttpListenerException) when (attempt < 5) { listener.Close(); }
        }
    }
}
