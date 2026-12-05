using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Sonara.Core;

/// <summary>Riconosce gli errori di rete che riguardano il PC (DNS, rete assente) e non il singolo brano.</summary>
public static class NetError
{
    /// <summary>Messaggio da mostrare se il PC non riesce a raggiungere il sito; null se l'errore è di altro tipo.</summary>
    public static string? Explain(Exception e)
    {
        for (Exception? x = e; x != null; x = x.InnerException)
        {
            if (x is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
                || x is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData })
                return "Il PC non riesce a trovare l'indirizzo del sito (problema di DNS). Controlla la connessione e il server DNS in Impostazioni → Rete e Internet, poi premi Riproduci.";
            if (x is SocketException { SocketErrorCode: SocketError.NetworkDown or SocketError.NetworkUnreachable or SocketError.HostUnreachable })
                return "Rete non raggiungibile. Controlla la connessione, poi premi Riproduci.";
        }
        return null;
    }

    private static readonly string[] Hosts = { "www.youtube.com", "music.youtube.com", "www.google.com" };

    /// <summary>Fotografia della rete per il log: schede attive con i loro DNS e prova di risoluzione dei siti.</summary>
    public static async Task<string> ReportAsync()
    {
        var s = new StringBuilder("Diagnosi di rete");
        s.AppendLine().Append($"  Sistema: {Environment.OSVersion.VersionString}");
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = n.GetIPProperties();
                var dns = string.Join(", ", p.DnsAddresses);
                var gw = string.Join(", ", p.GatewayAddresses.Select(g => g.Address));
                s.AppendLine().Append($"  Scheda «{n.Name}» ({n.Description}): DNS [{dns}] gateway [{gw}]");
                if (p.DnsAddresses.Any(IPAddress.IsLoopback))
                    s.AppendLine().Append("    ATTENZIONE: il DNS punta al PC stesso (127.x o ::1): serve un programma locale che risponda");
            }
        }
        catch (Exception e) { s.AppendLine().Append($"  Schede di rete non leggibili: {e.Message}"); }
        foreach (var h in Hosts)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var ip = await Dns.GetHostAddressesAsync(h).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                s.AppendLine().Append($"  {h}: {string.Join(", ", ip.Take(4))} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception e) { s.AppendLine().Append($"  {h}: NON risolto, {e.Message} ({sw.ElapsedMilliseconds} ms)"); }
        }
        return s.ToString();
    }
}
