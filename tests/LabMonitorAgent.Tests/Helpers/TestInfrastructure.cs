using System.Net;

namespace LabMonitorAgent.Tests.Helpers;

internal sealed class TempDirectoryScope : IDisposable
{
    public string RootPath { get; }

    public TempDirectoryScope(string? prefix = null)
    {
        string folderName = $"{prefix ?? "clums-agent-test"}-{Guid.NewGuid():N}";
        RootPath = Path.Combine(Path.GetTempPath(), folderName);
        Directory.CreateDirectory(RootPath);
    }

    public string GetPath(params string[] segments)
    {
        return Path.Combine([RootPath, .. segments]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup for temp test directories.
        }
    }
}

internal sealed record CapturedHttpRequest(
    HttpMethod Method,
    Uri? RequestUri,
    string? Body
);

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder;

    public List<CapturedHttpRequest> Requests { get; } = [];

    public StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder
    )
    {
        this.responder = responder;
    }

    public StubHttpMessageHandler(HttpStatusCode statusCode, string content = "")
        : this((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(content)
        }))
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        string? body = request.Content != null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : null;

        Requests.Add(new CapturedHttpRequest(request.Method, request.RequestUri, body));
        return await responder(request, cancellationToken);
    }
}

internal sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        return new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("http://localhost:8005/")
        };
    }
}
