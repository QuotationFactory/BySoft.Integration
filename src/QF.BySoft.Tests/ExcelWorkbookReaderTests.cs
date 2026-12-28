using System;
using System.IO;
using ClosedXML.Excel;
using FluentAssertions;
using QF.BySoft.Entities;
using QF.BySoft.LocalData;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

public class ExcelWorkbookReaderTests : IDisposable
{
    private readonly string _root = TestDirectory.Create();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Data")]
    [InlineData("data")]
    public void DataFolderIsFoundInAnyCase(string folder)
    {
        Write("MachineMapping.xlsx", folder, ["ResourceId", "MachineName"], ["id-1", "Laser"]);

        new ResourceMappingRepository(new(_root)).GetBySoftMachineName("ID-1").Should().Be("Laser");
    }

    [Fact]
    public void WorkbookIsParsedOnceUntilItChangesAndIsNotKeptOpen()
    {
        var reader = new ExcelWorkbookReader(_root);
        var path = Write("MachineMapping.xlsx", "Data", ["ResourceId", "MachineName"], ["id-1", "Laser"]);

        var rows = reader.ReadRows("MachineMapping.xlsx");

        reader.ReadRows("MachineMapping.xlsx").Should().BeSameAs(rows);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Opens only when nobody else has the file open
        }

        Write("MachineMapping.xlsx", "Data", ["ResourceId", "MachineName"], ["id-1", "Waterjet"]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        reader.Find("MachineMapping.xlsx", "id-1").Should().Be("Waterjet");
    }

    [Fact]
    public void MissingWorkbookIsNamed()
    {
        var act = () => new ResourceMappingRepository(new(_root)).GetBySoftMachineName("id-1");

        act.Should().Throw<ManufacturabilityException>().Which.Details.Should().Equal("MachineMapping.xlsx");
    }

    [Theory]
    [InlineData("100", "plate-100")]
    [InlineData("1000", "plate-1000")]
    [InlineData("10", "")]
    [InlineData("", "")]
    public void ArticleIsMatchedAsAWhole(string article, string expected)
    {
        Write("MaterialMapping.xlsx", "Data", ["ArticleCode", "MaterialName"], ["1000", "plate-1000"], [" 100 ", "plate-100"], ["", "nothing"]);

        new MaterialMappingRepository(new(_root)).GetMaterialCodeFromArticle(article).Should().Be(expected);
    }

    [Theory]
    [InlineData("almg3", "alu-2")]
    [InlineData("AlMg3,polished", "alu-polished")]
    [InlineData("steel", "")]
    public void MostSharedKeywordsWin(string keywords, string expected)
    {
        Write("MaterialMapping.xlsx", "Data", ["Group", "Keywords", "MaterialName"], ["alu", "AlMg3", "alu-2"], ["alu", "AlMg3; polished", "alu-polished"], ["", "steel", "no-group"]);

        new MaterialMappingRepository(new(_root)).GetMaterialCodeFromKeywords(keywords.Split(',')).Should().Be(expected);
    }

    [Theory]
    [InlineData("SheetCutting", "id-1", "Waterjet")]
    [InlineData("sheetcutting", "id-2", "Laser")]
    [InlineData("SheetBending", "id-1", "")]
    public void WorkingStepOfTheResourceGoesFirst(string workingStep, string resource, string expected)
    {
        Write("WorkingStepResourceMapping.xlsx", "Data", ["Step", "Resource", "Code"], ["SheetCutting", "", "Laser"], ["SheetCutting", "ID-1", "Waterjet"]);

        new WorkingStepResourceMappingRepository(new(_root)).GetCustomWorkingStepCode(workingStep, resource).Should().Be(expected);
    }

    [Fact]
    public void FeatureKeepsTheSpaceInFrontOfItsText()
    {
        Write("FeaturesMapping.xlsx", "Data", ["FeaturePath", "Text"], ["[DeburringV1].[DeburringTreatment].[OneSide]", " - one side"]);

        new FeaturesMappingRepository(new(_root)).GetCustomFeatureDescription("[DeburringV1].[DeburringTreatment].[OneSide]").Should().Be(" - one side");
    }

    private string Write(string fileName, string folder, params string[][] rows)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, fileName);
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet().Cell(1, 1).InsertData(rows);
        workbook.SaveAs(path);
        return path;
    }
}
