using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Models;
using QF.BySoft.Tests.Util;
using Versioned.ExternalDataContracts.Contracts.BoM;
using Versioned.ExternalDataContracts.Contracts.Features;
using Versioned.ExternalDataContracts.Enums;
using Xunit;

namespace QF.BySoft.Tests;

public class PartMappingServiceTests
{
    private readonly CheckBuilder _builder = new();

    [Fact]
    public void RequestGivesTheFieldsOfThePart()
    {
        _builder.Settings.DefaultDescriptionFieldFormat = "[default]";
        _builder.Settings.DefaultInfo1FieldFormat = "{BuyingPartyName}";
        var request = CheckBuilder.Request();
        (request.OrderNumber, request.ProjectReference, request.PartType.Name) = ("O1", "R1", "plate {OrderNumber}");

        var args = _builder.Mapping.GetPartArgs(request);

        args.Should().BeEquivalentTo(new UpdatePartArgs
        {
            MaterialName = "material-a", CuttingMachineName = "machine-b", BendingMachineName = "machine-b", Thickness = 3, RotationAllowance = 90, Priority = 1,
            Description = "Order number:'O1' Reference:'R1' PartName: 'plate {OrderNumber}' RowNumber:'0'",
            UserInfo1 = "Synthetic buyer", UserInfo2 = null, UserInfo3 = CheckBuilder.Key
        });
    }

    [Theory]
    [InlineData("mm", 3.0, false)]
    [InlineData("mm", 0.11811023622, true)]
    [InlineData("inch", 0.11811023622, false)]
    [InlineData("inch", 3.0, true)]
    [InlineData("inch", null, true)]
    public void ThicknessIsComparedInTheUnitOfTheMachine(string unit, double? inBySoft, bool needed)
    {
        _builder.Settings.MachineUnitOfMeasurement = unit;
        var request = CheckBuilder.Request(thickness: 3);

        PartMappingService.NeedsThickness(request.PartType, _builder.Mapping.GetPartArgs(request), Part(inBySoft)).Should().Be(needed);
    }

    [Fact]
    public void FlatDrawingAlwaysGetsAThicknessAndNoBending()
    {
        var request = CheckBuilder.Request();
        request.PartType.OriginalFileName = "plate.DXF";

        var args = _builder.Mapping.GetPartArgs(request);

        args.BendingMachineName.Should().BeNull();
        PartMappingService.NeedsThickness(request.PartType, args, Part(3)).Should().BeTrue();
    }

    [Fact]
    public void RequestWithoutThicknessIsRefused() => Refused(CheckBuilder.Request(thickness: 0), ManufacturabilityProblem.ThicknessNotSet);

    [Fact]
    public void UnknownUnitIsRefused()
    {
        _builder.Settings.MachineUnitOfMeasurement = "wrong";
        Refused(CheckBuilder.Request(), ManufacturabilityProblem.UnitNotSupported, "wrong");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingOrUnknownMaterialIsRefused(bool byKeywords)
    {
        _builder.Settings.MaterialMappingWithKeywords = byKeywords;
        var request = CheckBuilder.Request();
        _builder.Material = "";
        Refused(request, ManufacturabilityProblem.MaterialNotMapped, byKeywords ? "aluminum" : "article-1");

        request.PartType.Material = null!;
        Refused(request, ManufacturabilityProblem.MaterialNotSet);
    }

    [Fact]
    public void MissingOrUnknownMachineIsRefused()
    {
        var request = CheckBuilder.Request();
        _builder.Machine = "";
        Refused(request, ManufacturabilityProblem.MachineNotMapped, request.PartType.Activities[0].Resource!.ResourceId.ToString()!);

        _builder.Machine = "machine-b";
        request.PartType.Activities[1].Resource = null;
        Refused(request, ManufacturabilityProblem.BendingMachineNotSet);
        request.PartType.Activities.Clear();
        Refused(request, ManufacturabilityProblem.CuttingMachineNotSet);
    }

    [Theory]
    [InlineData(true, null, 90)]
    [InlineData(false, null, 1)]
    [InlineData(false, "LASER foil", 180)]
    public void RotationFollowsBendingAndSurface(bool bending, string? token, int expected)
    {
        var request = CheckBuilder.Request();
        request.PartType.Activities.RemoveAll(x => !bending && x.WorkingStepType == WorkingStepTypeV1.SheetBending);
        request.PartType.Material.SelectableArticles.SelectedArticle!.Tokens.AddRange(token is null ? [] : [token]);

        _builder.Mapping.GetPartArgs(request).RotationAllowance.Should().Be(expected);
    }

    [Theory]
    [InlineData(true, "Laser+Deburr one side")]
    [InlineData(false, "Laser+Deburr")]
    public void WorkingStepsGetTheirOwnNames(bool hasFeature, string expected)
    {
        _builder.Settings.DefaultInfo1FieldFormat = "{BoMItemActivityCustomName}";
        _builder.WorkingSteps.Setup(x => x.GetCustomWorkingStepCode("SheetCutting", It.IsAny<string>())).Returns("Laser");
        _builder.WorkingSteps.Setup(x => x.GetCustomWorkingStepCode("Deburring", It.IsAny<string>())).Returns("Deburr");
        _builder.WorkingSteps.Setup(x => x.GetCustomWorkingStepCode("SheetBending", It.IsAny<string>())).Returns("");
        _builder.Features.Setup(x => x.GetCustomFeatureDescription(It.Is<string>(path => path.StartsWith("[DeburringV1].[")))).Returns(" one side");
        var request = CheckBuilder.Request();
        request.PartType.Activities.Add(new BoMItemActivityV1 { WorkingStepType = WorkingStepTypeV1.Deburring });
        request.PartType.Features = new() { Deburring = hasFeature ? new DeburringV1() : null! };

        _builder.Mapping.GetPartArgs(request).UserInfo1.Should().Be(expected);
    }

    private void Refused(MetalHeaven.Agent.Shared.External.Messages.RequestManufacturabilityCheckOfPartTypeMessage request, ManufacturabilityProblem problem, params string[] details)
    {
        var exception = _builder.Mapping.Invoking(x => x.GetPartArgs(request)).Should().Throw<ManufacturabilityException>().Which;
        exception.Problem.Should().Be(problem);
        exception.Details.Should().Equal(details);
    }

    private static PartInfo Part(double? thickness)
    {
        return new PartInfo
        {
            Name = "step", Description = null, UserInfo1 = null, UserInfo2 = null, UserInfo3 = "", MaterialName = "", CuttingMachineName = null, BendingMachineName = null,
            Thickness = thickness
        };
    }
}
