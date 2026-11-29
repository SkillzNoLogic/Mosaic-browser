using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mosaic.Core.Tests.Productivity;

/// <summary>Serves one long article over loopback HTTP (Gecko's reader only judges http(s) pages).</summary>
internal sealed class ArticleServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);

    public ArticleServer()
    {
        listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/article";
        _ = AcceptAsync();
    }

    public string Url { get; }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = ServeAsync(client);
        }
    }

    private static async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await reader.ReadLineAsync(patience.Token);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(patience.Token))) { }
            var paragraph = "<p>Mosaic is a web browser with two engines. Every tab runs on Mozilla's Gecko or on "
                + "Chromium's Blink, and a tab can move from one engine to the other at any time, reloading its page there. "
                + "This paragraph exists to give the reader view enough text to consider the page an article worth reading.</p>";
            var body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>A long article</title></head>"
                + "<body><header><nav><a href=\"/\">Home</a></nav></header><main><article><h1>A long article</h1>"
                + string.Concat(Enumerable.Repeat(paragraph, 12)) + "</article></main><footer>Footer</footer></body></html>");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n"
                + "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head);
            await stream.WriteAsync(body);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or SocketException) { }
    }

    public void Dispose() => listener.Stop();
}
