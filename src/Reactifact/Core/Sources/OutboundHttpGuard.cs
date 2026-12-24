using System.Net;
using System.Net.Sockets;

namespace Reactifact;

/// <summary>Policy controlling outbound HTTP URL validation and DNS pinning.</summary>
/// <param name="AllowPrivateNetworks">Allow loopback/private/link-local targets for local infrastructure.</param>
public sealed record OutboundHttpPolicy(bool AllowPrivateNetworks = false)
{
    /// <summary>Strict default policy: public http(s) only, private/loopback/metadata blocked.</summary>
    public static OutboundHttpPolicy Default { get; } = new();

    /// <summary>Allows private/loopback targets (for operator-configured local services).</summary>
    public static OutboundHttpPolicy AllowLocal { get; } = new(AllowPrivateNetworks: true);
}

/// <summary>Shared SSRF guard for outbound HTTP clients and connectors.</summary>
public static class OutboundHttpGuard
{
    /// <summary>Validates scheme, host syntax and literal addresses against the policy.</summary>
    public static Uri ValidateUri(string url, OutboundHttpPolicy? policy = null, string paramName = "url")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("URL must be an absolute http(s) URI", paramName);
        }
        ValidateUri(uri, policy, paramName);
        return uri;
    }

    /// <summary>Validates an absolute URI against the policy.</summary>
    public static void ValidateUri(Uri uri, OutboundHttpPolicy? policy = null, string paramName = "uri")
    {
        ArgumentNullException.ThrowIfNull(uri);
        policy ??= OutboundHttpPolicy.Default;
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("URL must use http or https", paramName);
        }
        if (uri.UserInfo.Length > 0)
        {
            throw new ArgumentException("URL must not contain user information", paramName);
        }
        if (policy.AllowPrivateNetworks)
        {
            return;
        }
        var host = uri.IdnHost.TrimEnd('.');
        if (host.Length == 0 ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"URL host is not allowed: {uri.Host}", paramName);
        }
        if (IPAddress.TryParse(host, out var address) && IsBlockedAddress(address))
        {
            throw new ArgumentException($"URL address is not allowed: {uri.Host}", paramName);
        }
    }

    /// <summary>Resolves the host and rejects any blocked address.</summary>
    public static async ValueTask EnsureAllowedAsync(
        Uri uri, OutboundHttpPolicy? policy = null, CancellationToken cancellationToken = default)
    {
        policy ??= OutboundHttpPolicy.Default;
        ValidateUri(uri, policy);
        if (policy.AllowPrivateNetworks)
        {
            return;
        }
        var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"URL host could not be resolved: {uri.Host}");
        }
        if (addresses.Any(IsBlockedAddress))
        {
            throw new HttpRequestException($"URL host resolves to a blocked address: {uri.Host}");
        }
    }

    /// <summary>Returns true for loopback, private, link-local, metadata, unspecified and multicast addresses.</summary>
    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                   b[0] == 0 ||
                   b[0] >= 224;
        }
        var bytes = address.GetAddressBytes();
        return address.IsIPv6LinkLocal ||
               address.IsIPv6SiteLocal ||
               (bytes.Length >= 2 && (bytes[0] & 0xFE) == 0xFC) ||
               address.IsIPv6Multicast;
    }

    /// <summary>Creates a no-redirect handler that validates DNS answers at connect time.</summary>
    public static SocketsHttpHandler CreateHandler(OutboundHttpPolicy? policy = null)
    {
        var effective = policy ?? OutboundHttpPolicy.Default;
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = (context, cancellationToken) => ConnectValidatedAsync(context, effective, cancellationToken),
        };
    }

    /// <summary>Creates a default HttpClient with the outbound guard handler.</summary>
    public static HttpClient CreateClient(TimeSpan timeout, OutboundHttpPolicy? policy = null) =>
        new(CreateHandler(policy)) { Timeout = timeout };

    private static async ValueTask<Stream> ConnectValidatedAsync(
        SocketsHttpConnectionContext context,
        OutboundHttpPolicy policy,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || (!policy.AllowPrivateNetworks && addresses.Any(IsBlockedAddress)))
        {
            throw new HttpRequestException($"URL host is not allowed or resolves to a blocked address: {host}");
        }
        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                socket.Dispose();
            }
        }
        throw new HttpRequestException($"could not connect to {host}: {lastError?.Message}", lastError);
    }
}
