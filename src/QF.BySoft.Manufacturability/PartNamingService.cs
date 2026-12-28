using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     Where a part goes in BySoft and what it is called there. BySoft names a part after its geometry file
/// </summary>
public class PartNamingService(IOptions<BySoftIntegrationSettings> options, RequestPlaceholders placeholders)
{
    // Windows rules, also when the program runs elsewhere
    private const int MaxPathLength = 259;
    private static readonly char[] s_invalidFileNameChars = [.. "<>:\"/\\|?*", .. Enumerable.Range(0, 32).Select(x => (char)x)];

    private readonly BySoftIntegrationSettings _settings = options.Value;

    public string GetGeometryFilePath(string directory, RequestManufacturabilityCheckOfPartTypeMessage request)
    {
        var fileName = ReplaceInvalidFileNameChars(GetFileName(request));
        var filePath = Path.Combine(directory, fileName);
        if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(fileName).Trim('.')) || filePath.Length > MaxPathLength)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.PartNameNotUsable, fileName);
        }

        return filePath;
    }

    public string GetSubDirectory(RequestManufacturabilityCheckOfPartTypeMessage request)
    {
        // BySoft fails on a folder name that ends with a dot
        var root = _settings.DefaultApiSubDirectory;
        var buyingParty = request.BuyingPartyName?.Replace(".", "") ?? string.Empty;
        var directory = _settings.ApiSubDirectoryConfig switch
        {
            ApiSubDirectory.Default => root,
            ApiSubDirectory.None => string.Empty,
            ApiSubDirectory.BuyingPartyName => Path.Combine(root, buyingParty),
            ApiSubDirectory.BuyingPartyOrderNumber => Path.Combine(root, buyingParty, request.OrderNumber?.Replace(".", "") ?? string.Empty),
            ApiSubDirectory.BuyingPartyReference => Path.Combine(root, buyingParty, request.ProjectReference?.Replace(".", "") ?? string.Empty),
            ApiSubDirectory.BuyingPartyProjectId => Path.Combine(root, buyingParty, request.ProjectId.ToString()),
            ApiSubDirectory.BuyingCodeProjectId => Path.Combine(root,
                string.IsNullOrWhiteSpace(request.BuyingPartyCode) ? buyingParty : request.BuyingPartyCode, request.ProjectId.ToString()),
            _ => throw new InvalidOperationException($"Unknown ApiSubDirectoryConfig {_settings.ApiSubDirectoryConfig}")
        };

        return Path.GetInvalidPathChars().Aggregate(directory, (current, invalidChar) => current.Replace(invalidChar, '_'));
    }

    private string GetFileName(RequestManufacturabilityCheckOfPartTypeMessage request)
    {
        var part = request.PartType;
        var extension = Path.GetExtension(part.OriginalFileName) ?? string.Empty;
        var partName = ReplaceInvalidFileNameChars(part.Name ?? string.Empty);
        // A part of an assembly has no file of its own
        var originalName = part.AssemblyId == Constants.AssemblyIdRepresentingIndividualParts
            ? ReplaceInvalidFileNameChars(Path.GetFileNameWithoutExtension(part.OriginalFileName) ?? string.Empty)
            : partName;

        if (string.IsNullOrWhiteSpace(_settings.DefaultGeometryFileNameFormat))
        {
            return _settings.SavePartWithCombinedFileName ? $"{part.Id}_{originalName}{extension}" : $"{part.Id}{extension}";
        }

        return placeholders.Fill(_settings.DefaultGeometryFileNameFormat, request, new Dictionary<string, string>
        {
            ["OriginalFileNameWithExtension"] = originalName + extension,
            ["OriginalFileNameWithoutExtension"] = originalName,
            ["OriginalFileNameExtension"] = extension,
            ["PartNameWithExtension"] = partName + extension,
            ["PartNameWithoutExtension"] = partName
        });
    }

    private static string ReplaceInvalidFileNameChars(string name)
    {
        return s_invalidFileNameChars.Aggregate(name, (current, invalidChar) => current.Replace(invalidChar, '_'));
    }
}
