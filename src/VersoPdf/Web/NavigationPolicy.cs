namespace VersoPdf.Web;

public enum NavigationVerdict { Allow, Block, OfferExternalOpen }

// S2, pure part: only the tab's own viewer URL loads; a user-initiated http(s)/mailto link may be offered to the
// default browser after confirmation; everything else is blocked.
public sealed class NavigationPolicy(string initialUrl)
{
    public const int MaxExternalUrlLength = 2048;

    public NavigationVerdict Decide(string? url, bool isUserInitiated)
    {
        if (string.IsNullOrEmpty(url)) return NavigationVerdict.Block;
        var hash = url.IndexOf('#', StringComparison.Ordinal);
        if ((hash < 0 ? url : url[..hash]) == initialUrl) return NavigationVerdict.Allow;
        return isUserInitiated && TryValidateExternal(url, out _) ? NavigationVerdict.OfferExternalOpen : NavigationVerdict.Block;
    }

    // absoluteUri: what the confirmation shows and what is launched (IDN hosts in punycode, never the link text).
    public static bool TryValidateExternal(string? url, out string absoluteUri)
    {
        absoluteUri = "";
        if (string.IsNullOrEmpty(url) || url.Length > MaxExternalUrlLength || url.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == Uri.UriSchemeMailto)
        {
            // AbsoluteUri keeps a Unicode host: rebuilt with the punycode host. mailto's UserInfo is the address's local part.
            var local = uri.UserInfo.Length > 0 ? uri.UserInfo + "@" : "";
            absoluteUri = SafeMailto(uri.Scheme + ":" + local + HostAndPort(uri) + uri.PathAndQuery + uri.Fragment);
            return true;
        }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0) return false;
        // Our own tab origins are never "external".
        if (uri.Host.Length == 0 || uri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)) return false;
        absoluteUri = uri.Scheme + "://" + HostAndPort(uri) + uri.PathAndQuery + uri.Fragment;
        return true;
    }

    static string HostAndPort(Uri uri)
    {
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost; // Host keeps the IPv6 brackets
        return host + port;
    }

    // Only the recipient and the subject/body/cc/bcc fields reach the mail client (no attach=, no arbitrary headers).
    static string SafeMailto(string absolute)
    {
        var q = absolute.IndexOf('?', StringComparison.Ordinal);
        if (q < 0) return absolute;
        string[] allowed = ["subject", "body", "cc", "bcc"];
        var kept = absolute[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => allowed.Contains(p.Split('=')[0], StringComparer.OrdinalIgnoreCase));
        var query = string.Join('&', kept);
        return query.Length == 0 ? absolute[..q] : absolute[..q] + "?" + query;
    }
}
