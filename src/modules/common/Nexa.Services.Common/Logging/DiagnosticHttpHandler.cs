namespace Nexa.Services.Logging;

/// <summary>
/// Transport breadcrumbs for composition-owned clients. No URL paths, query strings, userinfo,
/// headers or bodies are logged. OAuth polling responses (including expected 400s) stay Debug;
/// transport/server failures remain visible without changing HTTP behavior.
/// </summary>
public sealed class DiagnosticHttpHandler(LogService log, HttpMessageHandler innerHandler)
    : DelegatingHandler(innerHandler)
{
    // Internal request option only. Never a wire header. Keep local diagnostics while
    // preventing upload failures and timings from feeding the general HTTP sampler.
    internal static readonly HttpRequestOptionsKey<bool> TelemetryUpload = new("Nexa.TelemetryUpload");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string module = request.Options.TryGetValue(TelemetryUpload, out bool upload) && upload ? "Telemetry" : "HTTP";
        using LogOperation operation = log.BeginOperation(module, "SendRequest",
            $"method={request.Method} host={request.RequestUri?.IdnHost}", LogLevel.Debug);
        try
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500) operation.Reject($"http.{(int)response.StatusCode}");
            else operation.Complete($"http_status={(int)response.StatusCode}");
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            operation.Cancel();
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            operation.Fail(exception);
            throw;
        }
    }
}
