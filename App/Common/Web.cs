using System.Net;
using System.Net.Sockets;

namespace WiiUUnityTools;

/// <summary>Files from the internet for the preview, such as the videos of Nintendo's manuals. Nothing in the local network can be reached.</summary>
internal static class Web
{
    public sealed record Got(byte[] Data, string Type);

    private const int Most = 64 << 20;

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies = false, UseProxy = false, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(10), AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = async (context, cancel) =>
        {
            var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancel)).Where(IsPublic).ToArray();
            if (addresses.Length == 0) throw new HttpRequestException("This address isn't on the internet.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancel);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    }) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = Most };

    /// <summary>Null when it can't be had.</summary>
    public static async Task<Got?> GetAsync(string url, string agent)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", agent);
            using var answer = await Client.SendAsync(request).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return null;
            return new(await answer.Content.ReadAsByteArrayAsync().ConfigureAwait(false), answer.Content.Headers.ContentType?.ToString() ?? Epub.TypeOf(address.AbsolutePath));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or SocketException) { return null; }
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal && !address.IsIPv6UniqueLocal && !address.IsIPv6Multicast && !address.Equals(IPAddress.IPv6Any);
        var b = address.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] is >= 64 and < 128);
    }
}
