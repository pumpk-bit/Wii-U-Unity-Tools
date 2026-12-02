using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WiiUUnityTools;

/// <summary>The CAT-R tools' settings and serial service (github.com: Wii-U-CAT-R-Tools), when they're on this PC.</summary>
internal static class CatR
{
    public static string Home => Environment.GetEnvironmentVariable("CATR_CONFIG_DIR") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "catr");

    private static string Config => Path.Combine(Home, "config.json");
    public static string ServiceFile => Path.Combine(Home, "serial.json");

    public static bool Installed => File.Exists(Config);
    public static bool ServiceRunning => File.Exists(ServiceFile);

    /// <summary>The cable's COM port and speed in catr's config.json.</summary>
    public static (string? Port, int Baud) Serial()
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Config));
            var root = json.RootElement;
            var port = root.TryGetProperty("serial_port", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            var baud = root.TryGetProperty("baud", out var b) && b.TryGetInt32(out var number) ? number : SerialLog.DefaultBaud;
            return (port, baud);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return (null, SerialLog.DefaultBaud); }
    }

    /// <summary>One request to catr's serial service, as its own app sends them.</summary>
    public static async Task<JsonDocument> AskAsync(Dictionary<string, object> request, CancellationToken token)
    {
        int port;
        using (var endpoint = JsonDocument.Parse(await File.ReadAllTextAsync(ServiceFile, token)))
        {
            var root = endpoint.RootElement;
            if (!root.TryGetProperty("token", out var key) || key.ValueKind != JsonValueKind.String || !root.TryGetProperty("port", out var number) || !number.TryGetInt32(out port))
                throw new IOException($"{ServiceFile} has no port and token");
            request["token"] = key.GetString()!;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n"), timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("catr's serial service closed without a reply");
        var reply = JsonDocument.Parse(line);
        if (reply.RootElement.ValueKind == JsonValueKind.Object && reply.RootElement.TryGetProperty("rpc_error", out var failure))
        {
            var message = failure.ValueKind == JsonValueKind.String ? failure.GetString() : failure.GetRawText();
            reply.Dispose();
            throw new IOException($"catr's serial service: {message}");
        }
        return reply;
    }
}
