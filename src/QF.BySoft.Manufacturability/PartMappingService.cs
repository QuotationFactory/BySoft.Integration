using System;
using System.IO;
using System.Linq;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Entities.Repositories;
using QF.BySoft.Manufacturability.Models;
using Versioned.ExternalDataContracts.Contracts.Article;
using Versioned.ExternalDataContracts.Contracts.BoM;
using Versioned.ExternalDataContracts.Enums;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     Translates a request into the material, machines and other fields of a BySoft part
/// </summary>
public class PartMappingService(
    IOptions<BySoftIntegrationSettings> options,
    IResourceMappingRepository machines,
    IMaterialMappingRepository materials,
    RequestPlaceholders placeholders)
{
    private const string DefaultDescription = "Order number:'{OrderNumber}' Reference:'{ProjectReference}' PartName: '{PartName}' RowNumber:'{RowNumber}'";
    private readonly BySoftIntegrationSettings _settings = options.Value;

    public UpdatePartArgs GetPartArgs(RequestManufacturabilityCheckOfPartTypeMessage request)
    {
        var part = request.PartType;
        return new UpdatePartArgs
        {
            MaterialName = GetMaterialName(part),
            BendingMachineName = HasBending(part) ? GetMachineName(part, WorkingStepTypeV1.SheetBending, ManufacturabilityProblem.BendingMachineNotSet) : null,
            CuttingMachineName = GetMachineName(part, WorkingStepTypeV1.SheetCutting, ManufacturabilityProblem.CuttingMachineNotSet),
            Thickness = GetThickness(part),
            RotationAllowance = GetRotationAllowance(part),
            Description = _settings.DefaultDescriptionFieldFormat.Equals("[Default]", StringComparison.OrdinalIgnoreCase)
                ? placeholders.Fill(DefaultDescription, request)
                : FillOrNull(_settings.DefaultDescriptionFieldFormat, request),
            UserInfo1 = FillOrNull(_settings.DefaultInfo1FieldFormat, request),
            UserInfo2 = FillOrNull(_settings.DefaultInfo2FieldFormat, request),
            UserInfo3 = $"key: [{request.ProjectId}_{part.Id}]",
            Priority = 1
        };
    }

    public static bool HasBending(PartTypeV1 part)
    {
        return !IsDxfOrDwg(part) && part.Activities.Any(x => x.WorkingStepType == WorkingStepTypeV1.SheetBending);
    }

    /// <summary>
    ///     A flat drawing has no thickness of its own; a 3D part only needs one when it differs. Both are in the unit of the machine
    /// </summary>
    public static bool NeedsThickness(PartTypeV1 part, UpdatePartArgs args, PartInfo partInfo)
    {
        return IsDxfOrDwg(part) || partInfo.Thickness is not { } current || args.Thickness is not { } wanted || Math.Abs(current - wanted) >= 0.0001;
    }

    private static bool IsDxfOrDwg(PartTypeV1 part)
    {
        return Path.GetExtension(part.OriginalFileName)?.ToLowerInvariant() is ".dxf" or ".dwg";
    }

    private static ArticleSummaryV1? GetArticle(PartTypeV1 part)
    {
        return part.Material?.SelectableArticles?.SelectedArticle;
    }

    private string? FillOrNull(string format, RequestManufacturabilityCheckOfPartTypeMessage request)
    {
        return string.IsNullOrEmpty(format) ? null : placeholders.Fill(format, request);
    }

    private string GetMaterialName(PartTypeV1 part)
    {
        var article = GetArticle(part);
        var wanted = _settings.MaterialMappingWithKeywords ? string.Join(", ", article?.Tokens ?? []) : article?.Id;
        if (string.IsNullOrWhiteSpace(wanted))
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.MaterialNotSet);
        }

        var name = _settings.MaterialMappingWithKeywords ? materials.GetMaterialCodeFromKeywords(article!.Tokens) : materials.GetMaterialCodeFromArticle(wanted);
        return string.IsNullOrWhiteSpace(name) ? throw new ManufacturabilityException(ManufacturabilityProblem.MaterialNotMapped, wanted) : name;
    }

    private string GetMachineName(PartTypeV1 part, WorkingStepTypeV1 workingStep, ManufacturabilityProblem notSet)
    {
        var resourceId = part.Activities.FirstOrDefault(x => x.WorkingStepType == workingStep)?.Resource?.ResourceId.ToString();
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new ManufacturabilityException(notSet);
        }

        var name = machines.GetBySoftMachineName(resourceId);
        return string.IsNullOrWhiteSpace(name) ? throw new ManufacturabilityException(ManufacturabilityProblem.MachineNotMapped, resourceId) : name;
    }

    private double GetThickness(PartTypeV1 part)
    {
        var thickness = GetArticle(part)?.Dimensions?.Thickness;
        var value = _settings.MachineUnitOfMeasurement switch
        {
            "mm" => thickness?.Millimeters,
            "inch" => thickness?.Inches,
            _ => throw new ManufacturabilityException(ManufacturabilityProblem.UnitNotSupported, _settings.MachineUnitOfMeasurement)
        };
        return value is null or 0 ? throw new ManufacturabilityException(ManufacturabilityProblem.ThicknessNotSet) : value.Value;
    }

    private int? GetRotationAllowance(PartTypeV1 part)
    {
        if (part.Activities.All(x => x.WorkingStepType != WorkingStepTypeV1.SheetCutting))
        {
            return null;
        }

        // A nesting direction set by the user counts as a surface that must keep its direction
        var hasSurfaceTreatment = part.NestingDirection is NestingDirectionV1.X or NestingDirectionV1.Y
                                  || (GetArticle(part)?.Tokens?.Any(x => _settings.KeywordsForPartWithSurfaceTreatment.Contains(x, StringComparer.OrdinalIgnoreCase)) ?? false);
        if (hasSurfaceTreatment)
        {
            return _settings.RotationAllowancePartWithSurfaceTreatment;
        }

        return part.Activities.Any(x => x.WorkingStepType == WorkingStepTypeV1.SheetBending)
            ? _settings.RotationAllowancePartWithBending
            : _settings.RotationAllowancePartWithoutBending;
    }
}
