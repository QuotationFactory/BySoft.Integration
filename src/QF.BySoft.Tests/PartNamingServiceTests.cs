using System;
using System.IO;
using FluentAssertions;
using QF.BySoft.Entities;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

public class PartNamingServiceTests
{
    private const string LooseParts = "b16785b2-d13a-4ba9-9104-3621bc29b212";
    private const string Assembly = "914c9358-f2e9-4862-b2b6-32c86e2eb3af";
    private readonly CheckBuilder _builder = new();

    [Theory]
    [InlineData("{OriginalFileNameWithoutExtension}.step", LooseParts, "drawing.step")]
    [InlineData("{OriginalFileNameWithoutExtension}{OriginalFileNameExtension}", LooseParts, "drawing.step")]
    [InlineData("{OriginalFileNameWithExtension}", LooseParts, "drawing.step")]
    [InlineData("{OriginalFileNameWithExtension}", Assembly, "bracket.v2.step")]
    [InlineData("{PartNameWithExtension}", LooseParts, "bracket.v2.step")]
    [InlineData("{PartNameWithExtension}", Assembly, "bracket.v2.step")]
    public void FileNameKeepsItsExtension(string format, string assemblyId, string expected)
    {
        GetFileName(format, "bracket.v2", assemblyId).Should().Be(expected);
    }

    [Theory]
    [InlineData("bracket", LooseParts, "bracket")]
    [InlineData("bracket.v2", Assembly, "bracket.v2")]
    [InlineData("bracket {OrderNumber}", Assembly, "bracket {OrderNumber}")]
    [InlineData("..\\bracket:a", Assembly, ".._bracket_a")]
    [InlineData("bracket/a", Assembly, "bracket_a")]
    public void PartIdAndPartNameGiveTheNameInBySoft(string partName, string assemblyId, string expected)
    {
        GetFileName("{PartTypeId}_{PartNameWithoutExtension}{OriginalFileNameExtension}", partName, assemblyId)
            .Should().Be($"{CheckBuilder.PartTypeId}_{expected}.step");
    }

    [Theory]
    [InlineData(false, LooseParts, "")]
    [InlineData(true, LooseParts, "_drawing")]
    [InlineData(true, Assembly, "_plate_a")]
    public void WithoutAFormatTheFileIsNamedAfterThePartId(bool combined, string assemblyId, string expected)
    {
        _builder.Settings.SavePartWithCombinedFileName = combined;

        GetFileName("", "plate/a", assemblyId).Should().Be($"{CheckBuilder.PartTypeId}{expected}.step");
    }

    [Theory]
    [InlineData("")]
    [InlineData("...")]
    [InlineData("a name that is far too long")]
    public void NameThatGivesNoUsableFileNameIsRefused(string partName)
    {
        var act = () => GetFileName("{PartNameWithExtension}", partName.StartsWith('a') ? partName.PadRight(300, 'g') : partName, Assembly);

        act.Should().Throw<ManufacturabilityException>().Which.Problem.Should().Be(ManufacturabilityProblem.PartNameNotUsable);
    }

    [Theory]
    [InlineData(ApiSubDirectory.Default, "checks")]
    [InlineData(ApiSubDirectory.None, "")]
    [InlineData(ApiSubDirectory.BuyingPartyName, "checks/Buyer BV")]
    [InlineData(ApiSubDirectory.BuyingPartyOrderNumber, "checks/Buyer BV/O1")]
    [InlineData(ApiSubDirectory.BuyingPartyReference, "checks/Buyer BV/R1")]
    [InlineData(ApiSubDirectory.BuyingPartyProjectId, "checks/Buyer BV/{project}")]
    [InlineData(ApiSubDirectory.BuyingCodeProjectId, "checks/C.1/{project}")]
    public void SubDirectoryFollowsTheSettings(ApiSubDirectory config, string expected)
    {
        _builder.Settings.DefaultApiSubDirectory = "checks";
        _builder.Settings.ApiSubDirectoryConfig = config;
        var request = CheckBuilder.Request();
        (request.BuyingPartyName, request.BuyingPartyCode, request.OrderNumber, request.ProjectReference) = ("Buyer B.V.", "C.1", "O.1", "R.1");

        _builder.Naming.GetSubDirectory(request).Replace('\\', '/').Should().Be(expected.Replace("{project}", CheckBuilder.ProjectId.ToString()));
    }

    private string GetFileName(string format, string partName, string assemblyId)
    {
        _builder.Settings.DefaultGeometryFileNameFormat = format;
        var request = CheckBuilder.Request();
        request.PartType.Name = partName;
        request.PartType.AssemblyId = Guid.Parse(assemblyId);
        request.PartType.OriginalFileName = "drawing.step";
        var directory = Path.Combine("exchange", "Step");

        var path = _builder.Naming.GetGeometryFilePath(directory, request);

        Path.GetDirectoryName(path).Should().Be(directory);
        return Path.GetFileName(path);
    }
}
