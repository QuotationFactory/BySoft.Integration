using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     One log line per BySoft call
/// </summary>
public class BySoftCallLoggingHandler(ILogger<BySoftCallLoggingHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        var response = await base.SendAsync(request, cancellationToken);
        logger.LogInformation("BySoft {Method} {Path} gave HTTP {StatusCode} in {ElapsedMilliseconds} ms",
            request.Method.Method, request.RequestUri?.AbsolutePath, (int)response.StatusCode, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        return response;
    }
}
