using System.Threading;
using System.Threading.Tasks;
using MetalHeaven.Agent.Shared.External.Messages;
using QF.BySoft.Manufacturability.Models;

namespace QF.BySoft.Manufacturability.Interfaces;

/// <summary>
///     Tells whoever asked for the check how far it is
/// </summary>
public delegate Task ReportFeedback(EventLog feedback, CancellationToken cancellationToken);

/// <summary>
///     Puts one part in BySoft and lets BySoft check it.
///     requestId identifies the content of one request: only that request may finish a part it imported
/// </summary>
public interface IBySoftManufacturabilityCheck
{
    Task<BySoftCheckResult> CheckAsync(RequestManufacturabilityCheckOfPartTypeMessage request, string geometryFilePath, string requestId, ReportFeedback report,
        CancellationToken cancellationToken);
}
