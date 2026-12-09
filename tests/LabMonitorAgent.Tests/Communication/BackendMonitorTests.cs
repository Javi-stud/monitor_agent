using System.Net;
using LabMonitorAgent.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabMonitorAgent.Tests.Communication;

public class BackendMonitorTests
{
    [Fact]
    public async Task IsAvailableAsync_ReturnsTrueOnSuccessStatusCode()
    {
        StubHttpMessageHandler handler = new(HttpStatusCode.OK);
        BackendMonitor monitor = new(
            new StubHttpClientFactory(handler),
            NullLogger<BackendMonitor>.Instance
        );

        bool available = await monitor.IsAvailableAsync(CancellationToken.None);

        Assert.True(available);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/health", request.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task IsAvailableAsync_ReturnsFalseOnErrorStatusOrHttpException()
    {
        BackendMonitor serverErrorMonitor = new(
            new StubHttpClientFactory(new StubHttpMessageHandler(HttpStatusCode.ServiceUnavailable)),
            NullLogger<BackendMonitor>.Instance
        );
        Assert.False(await serverErrorMonitor.IsAvailableAsync(CancellationToken.None));

        BackendMonitor networkErrorMonitor = new(
            new StubHttpClientFactory(new StubHttpMessageHandler((_, _) => throw new HttpRequestException("refused"))),
            NullLogger<BackendMonitor>.Instance
        );
        Assert.False(await networkErrorMonitor.IsAvailableAsync(CancellationToken.None));
    }
}
