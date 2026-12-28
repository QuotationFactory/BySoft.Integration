using System;
using System.Collections.Generic;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using QF.BySoft.Entities;
using QF.BySoft.Entities.Repositories;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Interfaces;

namespace QF.BySoft.Tests.Util;

/// <summary>
///     The parts of a check, with mappings that know every material and machine unless a test says otherwise
/// </summary>
public class CheckBuilder
{
    public static readonly Guid ProjectId = Guid.Parse("11111111-5862-463b-9cdd-0e4005be86ba");
    public static readonly Guid PartTypeId = Guid.Parse("22222222-5684-4e3e-80e4-8b33af25c25b");
    public static readonly string Key = $"key: [{ProjectId}_{PartTypeId}]";

    public BySoftIntegrationSettings Settings { get; } = SettingsBuilder.GetBySoftIntegrationSettings();
    public string Material { get; set; } = "material-a";
    public string Machine { get; set; } = "machine-b";
    public ILogger<BySoftManufacturabilityCheck> Logger { get; set; } = NullLogger<BySoftManufacturabilityCheck>.Instance;
    public Mock<IWorkingStepResourceMappingRepository> WorkingSteps { get; } = new();
    public Mock<IFeaturesMappingRepository> Features { get; } = new();

    public RequestPlaceholders Placeholders => new(WorkingSteps.Object, Features.Object);
    public PartNamingService Naming => new(Options.Create(Settings), Placeholders);
    public ManufacturabilityResponseFactory Responses => new(Options.Create(Settings));

    public PartMappingService Mapping => new(
        Options.Create(Settings),
        Mock.Of<IResourceMappingRepository>(x => x.GetBySoftMachineName(It.IsAny<string>()) == Machine),
        Mock.Of<IMaterialMappingRepository>(x => x.GetMaterialCodeFromKeywords(It.IsAny<IEnumerable<string>>()) == Material
                                                 && x.GetMaterialCodeFromArticle(It.IsAny<string>()) == Material),
        Placeholders);

    public BySoftManufacturabilityCheck Check(IBySoftApi api) => new(Options.Create(Settings), Naming, Mapping, Responses, api, Logger);

    public static RequestManufacturabilityCheckOfPartTypeMessage Request(double thickness = 3)
    {
        return RequestBuilder.GetRequest(ProjectId, PartTypeId, new Uri("https://example.invalid/part.step"), Guid.NewGuid(), "article-1", ["aluminum"], thickness);
    }
}
