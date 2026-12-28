using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MetalHeaven.Agent.Shared.External.Messages;
using QF.BySoft.Entities.Repositories;
using Versioned.ExternalDataContracts.Contracts.BoM;
using Versioned.ExternalDataContracts.Contracts.Features;
using Versioned.ExternalDataContracts.Enums;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     Fills the {placeholders} of a format in the settings with values of the request
/// </summary>
public class RequestPlaceholders(IWorkingStepResourceMappingRepository workingSteps, IFeaturesMappingRepository features)
{
    public string Fill(string format, RequestManufacturabilityCheckOfPartTypeMessage request, IReadOnlyDictionary<string, string>? fileNames = null)
    {
        // One pass: a placeholder inside a part name or reference is text
        return Regex.Replace(format, @"\{(\w+)\}", match => match.Groups[1].Value switch
        {
            "BuyingPartyName" => request.BuyingPartyName,
            "BuyingPartyCode" => request.BuyingPartyCode,
            "ProjectId" => request.ProjectId.ToString(),
            "PartTypeId" => request.PartType.Id.ToString(),
            "OrderNumber" => request.OrderNumber,
            "ProjectReference" => request.ProjectReference,
            "PartName" => request.PartType.Name,
            "RowNumber" => request.PartType.RowNumber.ToString(),
            "BoMItemActivityCustomName" => string.Join('+', request.PartType.Activities.Select(x => GetCustomName(x, request.PartType)).Where(x => x.Length > 0)),
            var name => fileNames?.GetValueOrDefault(name) ?? match.Value
        } ?? string.Empty);
    }

    private string GetCustomName(BoMItemActivityV1 activity, PartTypeV1 part)
    {
        var code = workingSteps.GetCustomWorkingStepCode(activity.WorkingStepType.ToString(), activity.Resource?.ResourceId.ToString() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        return activity.WorkingStepType == WorkingStepTypeV1.Deburring && part.Features?.Deburring is { } deburring
            ? code + features.GetCustomFeatureDescription(GetFeaturePath(deburring))
            : code;
    }

    private static string GetFeaturePath(DeburringV1 deburring)
    {
        return string.Concat(typeof(DeburringV1).GetProperties()
            .Select(property => (property.Name, Value: property.GetValue(deburring)))
            .Where(x => x.Value != null)
            .Select(x => $"[{nameof(DeburringV1)}].[{x.Name}].[{x.Value}]"));
    }
}
