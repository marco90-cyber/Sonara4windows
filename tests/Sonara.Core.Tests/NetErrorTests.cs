using System.Net.Sockets;
using Sonara.Core;
using Xunit;

public class NetErrorTests
{
    [Fact]
    public void DnsFailureIsExplained()
    {
        var e = new HttpRequestException(HttpRequestError.NameResolutionError, "Host sconosciuto",
            new SocketException((int)SocketError.HostNotFound));
        Assert.Contains("DNS", NetError.Explain(e));
    }

    [Fact]
    public void WrappedNetworkDownIsExplained() =>
        Assert.Contains("Rete", NetError.Explain(new IOException("x", new SocketException((int)SocketError.NetworkUnreachable))));

    [Fact]
    public async Task ReportListsTheTestedSites() =>
        Assert.Contains("www.youtube.com", await NetError.ReportAsync());

    [Fact]
    public void OtherErrorsAreNotNetworkProblems() => Assert.Null(NetError.Explain(new IOException("Download non riuscito")));
}
