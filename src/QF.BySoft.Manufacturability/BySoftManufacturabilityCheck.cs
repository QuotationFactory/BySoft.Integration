using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability.Interfaces;
using QF.BySoft.Manufacturability.Models;

namespace QF.BySoft.Manufacturability;

public class BySoftManufacturabilityCheck(
    IOptions<BySoftIntegrationSettings> options,
    PartNamingService naming,
    PartMappingService mapping,
    ManufacturabilityResponseFactory responses,
    IBySoftApi bySoftApi,
    ILogger<BySoftManufacturabilityCheck> logger) : IBySoftManufacturabilityCheck
{
    public async Task<BySoftCheckResult> CheckAsync(RequestManufacturabilityCheckOfPartTypeMessage request, string geometryFilePath, string requestId, ReportFeedback report,
        CancellationToken cancellationToken)
    {
        // Material and machines first: a request that cannot be finished creates no part
        var args = mapping.GetPartArgs(request);

        // From here on only this uri is used: its guid is the part, a name is not
        var (partUri, partInfo) = await FindOrImportAsync(request, args, geometryFilePath, requestId, cancellationToken);
        await report(responses.CreateFeedback(request, x => x.PartReady(Path.GetFileNameWithoutExtension(geometryFilePath))), cancellationToken);

        if (!PartMappingService.NeedsThickness(request.PartType, args, partInfo))
        {
            args.Thickness = null;
        }

        try
        {
            await bySoftApi.UpdatePartAsync(partUri, args, cancellationToken);
        }
        catch (ManufacturabilityException) when (string.IsNullOrEmpty(partInfo.UserInfo3))
        {
            // Without a key it is the import of this request, and no later request may touch it
            try
            {
                await bySoftApi.DeletePartAsync(partUri, cancellationToken);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Part {PartUri} could not be removed after a failed update", partUri);
            }

            throw;
        }

        var hasBending = PartMappingService.HasBending(request.PartType);
        var bending = hasBending ? await bySoftApi.SetBendingTechnologyAsync(partUri, cancellationToken) : null;
        var cutting = await bySoftApi.SetCuttingTechnologyAsync(partUri, cancellationToken);
        await report(responses.CreateFeedback(request, x => x.TechnologyReady()), cancellationToken);

        var check = await bySoftApi.CheckPartAsync(partUri, cancellationToken);
        if (!options.Value.SavePartInBySoft)
        {
            await bySoftApi.DeletePartAsync(partUri, cancellationToken);
        }

        return new BySoftCheckResult(partUri, args, hasBending, bending, cutting, check);
    }

    /// <summary>
    ///     Finds the part of an earlier check, or imports it. A part that is not provably ours is refused, not changed and not deleted
    /// </summary>
    private async Task<(string PartUri, PartInfo PartInfo)> FindOrImportAsync(RequestManufacturabilityCheckOfPartTypeMessage request, UpdatePartArgs args, string geometryFilePath,
        string requestId, CancellationToken cancellationToken)
    {
        var partName = Path.GetFileNameWithoutExtension(geometryFilePath);
        var subDirectory = naming.GetSubDirectory(request);
        // Each request imports into its own folder, so a part found there is the import of this request
        var importDirectory = Path.Combine(subDirectory, requestId);

        var partUri = await bySoftApi.GetUriFromPartNameAsync(partName, subDirectory, true, cancellationToken);
        if (partUri != null)
        {
            var existing = await bySoftApi.GetPartInfoAsync(partUri, cancellationToken);
            if (string.IsNullOrEmpty(existing.UserInfo3))
            {
                // A run that stopped between import and update leaves a part without a key
                if (partUri != await bySoftApi.GetUriFromPartNameAsync(partName, importDirectory, false, cancellationToken))
                {
                    throw new ManufacturabilityException(ManufacturabilityProblem.PartWithoutKey, partName, partUri);
                }
            }
            else if (!existing.UserInfo3.Equals(args.UserInfo3, StringComparison.OrdinalIgnoreCase))
            {
                throw new ManufacturabilityException(ManufacturabilityProblem.PartOfAnotherProject, partName, existing.UserInfo3);
            }

            if (!options.Value.AlwaysImportGeometry)
            {
                return (partUri, existing);
            }

            await bySoftApi.DeletePartAsync(partUri, cancellationToken);
        }

        await bySoftApi.ImportPartAsync(geometryFilePath, importDirectory, cancellationToken);
        partUri = await bySoftApi.GetUriFromPartNameAsync(partName, importDirectory, false, cancellationToken)
                  ?? throw new ManufacturabilityException(ManufacturabilityProblem.PartNotImported, partName);
        var imported = await bySoftApi.GetPartInfoAsync(partUri, cancellationToken);
        return string.IsNullOrEmpty(imported.UserInfo3)
            ? (partUri, imported)
            : throw new ManufacturabilityException(ManufacturabilityProblem.PartOfAnotherProject, partName, imported.UserInfo3);
    }
}
