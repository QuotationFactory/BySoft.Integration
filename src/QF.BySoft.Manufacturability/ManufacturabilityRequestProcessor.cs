using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Logging;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability.Interfaces;

namespace QF.BySoft.Manufacturability;

public enum ManufacturabilityStatus
{
    /// <summary>BySoft gave a verdict</summary>
    Completed,

    /// <summary>The request itself has to change first</summary>
    Refused,

    /// <summary>A technical fault: the same request can succeed later</summary>
    Failed,

    /// <summary>This part is being checked already. There is no response</summary>
    Duplicate
}

public record ManufacturabilityOutcome(ManufacturabilityStatus Status, RequestManufacturabilityCheckOfPartTypeMessageResponse? Response);

/// <summary>
///     Turns one request into one response. Knows nothing of how a request arrives or how the response is delivered
/// </summary>
public class ManufacturabilityRequestProcessor(
    PartNamingService naming,
    GeometryDownloader downloader,
    IBySoftManufacturabilityCheck check,
    ManufacturabilityResponseFactory responses,
    InFlightRequests inFlight,
    ILogger<ManufacturabilityRequestProcessor> logger)
{
    public async Task<ManufacturabilityOutcome> ProcessAsync(RequestManufacturabilityCheckOfPartTypeMessage request, string requestId, Func<string> getDrawingDirectory, ReportFeedback report,
        CancellationToken cancellationToken)
    {
        if (!inFlight.TryEnter(request.ProjectId, request.PartType.Id))
        {
            return new ManufacturabilityOutcome(ManufacturabilityStatus.Duplicate, null);
        }

        var start = Stopwatch.GetTimestamp();
        string? partName = null;
        try
        {
            var geometryFilePath = naming.GetGeometryFilePath(getDrawingDirectory(), request);
            partName = Path.GetFileNameWithoutExtension(geometryFilePath);
            await downloader.DownloadAsync(request.StepFileUrl, geometryFilePath, cancellationToken);

            var result = await check.CheckAsync(request, geometryFilePath, requestId, report, cancellationToken);
            var response = responses.CreateResponse(request, partName, result);
            logger.LogInformation(
                "Checked project {ProjectId} part {PartTypeId}: manufacturable {IsManufacturable}, BySoft {State}, bending {Bending}, cutting {Cutting}, uri {PartUri}, " +
                "material {Material}, thickness {Thickness}, cutting machine {CuttingMachine}, bending machine {BendingMachine}, {ElapsedMilliseconds} ms",
                request.ProjectId, request.PartType.Id, response.IsManufacturable, result.Check.State, result.Bending?.Status, result.Cutting?.Status, result.PartUri,
                result.Part.MaterialName, result.Part.Thickness, result.Part.CuttingMachineName, result.Part.BendingMachineName, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return new ManufacturabilityOutcome(ManufacturabilityStatus.Completed, response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var problem = exception as ManufacturabilityException ?? new ManufacturabilityException(ManufacturabilityProblem.Unexpected, exception);
            logger.Log(problem.IsRefusal ? LogLevel.Warning : LogLevel.Error, exception,
                "No verdict for project {ProjectId} part {PartTypeId}: {Problem}", request.ProjectId, request.PartType.Id, problem.Problem);
            return new ManufacturabilityOutcome(problem.IsRefusal ? ManufacturabilityStatus.Refused : ManufacturabilityStatus.Failed,
                responses.CreateResponse(request, partName, problem));
        }
        finally
        {
            inFlight.Exit(request.ProjectId, request.PartType.Id);
        }
    }
}
