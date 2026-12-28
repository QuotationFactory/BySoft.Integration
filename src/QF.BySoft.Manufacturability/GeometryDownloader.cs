using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using QF.BySoft.Entities;

namespace QF.BySoft.Manufacturability;

public class GeometryDownloader(HttpClient httpClient)
{
    public async Task DownloadAsync(Uri address, string filePath, CancellationToken cancellationToken)
    {
        try
        {
            await File.WriteAllBytesAsync(filePath, await httpClient.GetByteArrayAsync(address, cancellationToken), cancellationToken);
        }
        // Without the address: its query is the signature that opens the file
        catch (HttpRequestException exception)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.DrawingNotAvailable,
                exception.StatusCode is { } status ? $"HTTP {(int)status}" : exception.HttpRequestError.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.DrawingNotAvailable, "timeout");
        }
    }
}
