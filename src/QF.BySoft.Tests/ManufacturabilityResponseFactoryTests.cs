using System;
using System.Linq;
using FluentAssertions;
using MetalHeaven.Agent.Shared.External.Messages;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Models;
using QF.BySoft.Tests.Util;
using Versioned.ExternalDataContracts.Contracts.Resource;
using Versioned.ExternalDataContracts.Enums;
using Xunit;

namespace QF.BySoft.Tests;

public class ManufacturabilityResponseFactoryTests
{
    private static readonly SetTechnologyResponse s_ok = new() { Status = "Ok", Message = "" };
    private readonly CheckBuilder _builder = new();

    [Theory]
    [InlineData("Ok", null, true)]
    [InlineData("OK", null, true)]
    [InlineData("WarningFound", null, true)]
    [InlineData("WarningFound", "Bending time", true)]
    [InlineData("WarningFound", "open CONTOURS", false)]
    [InlineData("Ok", "Open contours", false)]
    [InlineData("ErrorFound", null, false)]
    [InlineData(null, null, false)]
    [InlineData("", null, false)]
    [InlineData("Unknown", null, false)]
    public void OnlyAKnownPositiveStateWithoutRefusedWarningPasses(string? state, string? warning, bool expected)
    {
        _builder.Settings.WarningsAsErrors = ["Open contours"];

        // The API declares every list as nullable
        var response = Create(s_ok, s_ok, new CheckPartResponse
        {
            State = state, BendingDetails = null, GeometryDetails = null,
            CuttingDetails = warning is null ? null : [new() { State = "WarningFound", Description = warning }]
        });

        response.IsManufacturable.Should().Be(expected);
        response.EventLogs.Any(x => x.Level == EventLogLevel.Error).Should().Be(!expected, "a refusal has a reason");
    }

    [Theory]
    [InlineData("Ok", true, null)]
    [InlineData("Warning", true, EventLogLevel.Warning)]
    [InlineData("Error", false, EventLogLevel.Error)]
    [InlineData("error", false, EventLogLevel.Error)]
    [InlineData(null, true, EventLogLevel.Warning)]
    public void StatusOfEachTechnologyCounts(string? status, bool manufacturable, EventLogLevel? level)
    {
        var technology = new SetTechnologyResponse { Status = status, Message = "Reason of BySoft." };
        foreach (var response in new[] { Create(technology, s_ok), Create(s_ok, technology) })
        {
            response.IsManufacturable.Should().Be(manufacturable);
            var logs = response.EventLogs.Where(x => x.Level != EventLogLevel.Information).ToList();
            logs.Select(x => (EventLogLevel?)x.Level).Should().Equal(level is null ? [] : [level]);
            logs.Should().OnlyContain(x => x.Message.Contains("'Reason of BySoft'."));
        }
    }

    [Fact]
    public void WarningOfTheBendingIsShownAndLeavesTheVerdictToCheckPart()
    {
        // Recorded answer of BySoft
        var warning = new SetTechnologyResponse { Status = "Warning", Message = "Unable to create the bending sequence." };

        var passed = Create(warning, s_ok);
        passed.IsManufacturable.Should().BeTrue();
        passed.EventLogs.Select(x => (x.Level, x.Message)).Should().Equal(
            (EventLogLevel.Warning, "BySoft has a remark about the bending of this part: 'Unable to create the bending sequence'. Check this in BySoft CAM."),
            (EventLogLevel.Information, "BySoft check OK, with remarks: part step can be made."));

        Create(warning, s_ok, new CheckPartResponse { State = "ErrorFound" }).IsManufacturable.Should().BeFalse();
    }

    [Fact]
    public void ResponseCarriesTheKeysOfQuotationFactory()
    {
        var response = Create(s_ok, s_ok);

        response.ProjectId.Should().Be(CheckBuilder.ProjectId);
        response.PartTypeId.Should().Be(CheckBuilder.PartTypeId);
        response.ExternalKey.Should().Be("part-name");
#pragma warning disable CS0612 // Obsolete without a successor in this version of the package
        response.WorkingStepKey.PrimaryWorkingStep.Should().Be(WorkingStepTypeV1.SheetBending);
#pragma warning restore CS0612
    }

    [Fact]
    public void DetailThatIsOkIsNotMentioned()
    {
        Create(s_ok, s_ok, new CheckPartResponse { State = "Ok", GeometryDetails = [new() { State = "Ok", Description = "Open contours" }] })
            .EventLogs.Should().ContainSingle().Which.Message.Should().Be("BySoft check OK: part step can be made.");
    }

    [Theory]
    [InlineData(MessageLanguage.En, "Bending sequence", "BySoft finds no possible bending order. Change the bends or set the order in BySoft CAM. (BySoft: Bending sequence)")]
    [InlineData(MessageLanguage.Nl, "Bending sequence", "BySoft vindt geen mogelijke zetvolgorde. Pas de zettingen aan of stel de volgorde in BySoft CAM in. (BySoft: Bending sequence)")]
    [InlineData(MessageLanguage.Nl, "buigvolgorde", "BySoft vindt geen mogelijke zetvolgorde. Pas de zettingen aan of stel de volgorde in BySoft CAM in. (BySoft: buigvolgorde)")]
    [InlineData(MessageLanguage.En, "Contours shorter than 0.5 mm", "A contour is very short. Check for loose line pieces in the drawing. (BySoft: Contours shorter than 0.5 mm)")]
    [InlineData(MessageLanguage.Nl, "Contouren korter 0,5 mm", "Een contour is erg kort. Controleer de tekening op losse lijnstukjes. (BySoft: Contouren korter 0,5 mm)")]
    [InlineData(MessageLanguage.En, "Z bends", "BySoft reports 'Z bends' for the bending. Check this in BySoft CAM.")]
    [InlineData(MessageLanguage.Nl, "Z bends", "BySoft meldt 'Z bends' bij zetten. Controleer dit in BySoft CAM.")]
    public void LabelsOfBySoftBecomeCauseAndAction(MessageLanguage language, string label, string expected)
    {
        new ManufacturabilityMessageFormatter(language).Detail(CheckArea.Bending, label).Should().Be(expected);
    }

    [Theory]
    [InlineData("System.InvalidOperationException: No tool found.\r\n   at Vendor.Cam.Bend(Part part) in C:\\src\\Bend.cs:line 12", "No tool found")]
    [InlineData("No tool found. at Vendor.Cam.Bend(Part part)", "No tool found")]
    [InlineData("See https://host.invalid/file.step?sig=secret now", "See https://host.invalid/file.step now")]
    [InlineData("Could not be placed at the backgauge (left)", "Could not be placed at the backgauge (left)")]
    public void TextOfBySoftIsCleaned(string text, string expected)
    {
        new ManufacturabilityMessageFormatter(MessageLanguage.En).TechnologyFailed(CheckArea.Bending, text).Should().Contain($"'{expected}'");
    }

    [Fact]
    public void EveryProblemHasATextInBothLanguages()
    {
        foreach (var problem in Enum.GetValues<ManufacturabilityProblem>())
        {
            var exception = new ManufacturabilityException(problem, "first", "second", "third");
            var en = new ManufacturabilityMessageFormatter(MessageLanguage.En).Problem(exception);
            var nl = new ManufacturabilityMessageFormatter(MessageLanguage.Nl).Problem(exception);

            nl.Should().NotBe(en).And.NotContain("{");
            en.Contains("unexpected").Should().Be(problem == ManufacturabilityProblem.Unexpected, "{0} has a text of its own", problem);
        }
    }

    private RequestManufacturabilityCheckOfPartTypeMessageResponse Create(SetTechnologyResponse bending, SetTechnologyResponse cutting, CheckPartResponse? check = null)
    {
        var request = CheckBuilder.Request();
#pragma warning disable CS0612 // Obsolete without a successor in this version of the package
        request.WorkingStepKey = new WorkingStepKeyV1(WorkingStepTypeV1.SheetBending, WorkingStepTypeV1.SheetBending);
#pragma warning restore CS0612
        return _builder.Responses.CreateResponse(request, "part-name",
            new BySoftCheckResult("box://part", _builder.Mapping.GetPartArgs(request), true, bending, cutting, check ?? new CheckPartResponse { State = "Ok" }));
    }
}
