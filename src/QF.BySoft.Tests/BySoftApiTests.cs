using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Contrib.HttpClient;
using Newtonsoft.Json;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Helpers;
using QF.BySoft.Manufacturability.Models;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

public class BySoftApiTests
{
    private const string StepFilePathName = "C:\\temp\\step.step";

    private const string DefaultSubDirectory = "manufacturability-check";

    // BySoft API variables for Mock
    private readonly string _apiBasePath;
    private readonly SetTechnologyResponse _bendingResponse;
    private readonly BySoftIntegrationSettings _bySoftIntegrationSettings;
    private readonly List<string> _partNameResult;

    public BySoftApiTests()
    {
        // The constructor runs for every test, so variables will be reset before each test.
        _bySoftIntegrationSettings = SettingsBuilder.GetBySoftIntegrationSettings();
        _apiBasePath =
            $"{_bySoftIntegrationSettings.BySoftApiServer}:{_bySoftIntegrationSettings.BySoftApiPort}/{_bySoftIntegrationSettings.BySoftApiRootPath}";
        _partNameResult = new List<string>
        {
            $"box://Parts/API/{DefaultSubDirectory}/step",
            "box://dummy"
        };
        _bendingResponse = new SetTechnologyResponse
        {
            Status = "Ok",
            Message = ""
        };
    }


    [Fact]
    public async Task ApiImportPartFailedShouldThrowErrorWithResponseBody()
    {
        // Arrange
        // Mocks
        var integrationSettingsMock = IntegrationSettingsMock(_bySoftIntegrationSettings);
        var httpMessageHandlerMock = HttpMessageHandlerMock(_apiBasePath, StepFilePathName, DefaultSubDirectory,
            _partNameResult, _bendingResponse, HttpStatusCode.BadRequest);
        var httpClient = httpMessageHandlerMock.CreateClient();

        var sut = new BySoftApi(
            httpClient,
            integrationSettingsMock.Object
        );

        // Act
        var act = () => sut.ImportPartAsync(StepFilePathName, DefaultSubDirectory, CancellationToken.None);

        // Assert
        await act
            .Should().ThrowAsync<ApplicationException>()
            .Where(e => e.Message.StartsWith("BySoftCallFailed: ImportPart, HTTP 400"));
    }

    [Fact]
    public async Task ApiGetUriFromPartNameFailedShouldThrowErrorAsync()
    {
        // Arrange
        // Mocks
        var integrationSettingsMock = IntegrationSettingsMock(_bySoftIntegrationSettings);
        var httpMessageHandlerMock =
            HttpMessageHandlerMock(_apiBasePath, StepFilePathName, DefaultSubDirectory, _partNameResult, _bendingResponse);
        // Overwrite the GetPartUrisName part handler, return false the first time, returns true the second call
        // http://localhost:56111/api/v1/Parts/GetPartUris?name=project-x
        var partName = Path.GetFileNameWithoutExtension(_partNameResult.First());
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Get,
                $"{_apiBasePath}/Parts/GetPartUris?name={partName.EscapeUriString()}")
            .ReturnsResponse(HttpStatusCode.BadRequest);

        var httpClient = httpMessageHandlerMock.CreateClient();

        var sut = new BySoftApi(
            httpClient,
            integrationSettingsMock.Object
        );

        // Act
        Func<Task> act = () => sut.GetUriFromPartNameAsync(partName, DefaultSubDirectory, false, CancellationToken.None);

        // Assert
        await act
            .Should().ThrowAsync<ApplicationException>()
            .Where(e => e.Message.StartsWith("BySoftCallFailed: GetPartUris, HTTP 400"));
    }

    [Fact]
    public async Task ApiUpdatePartFailedShouldThrowErrorAsync()
    {
        // Arrange
        // Mocks
        var integrationSettingsMock = IntegrationSettingsMock(_bySoftIntegrationSettings);
        var httpMessageHandlerMock =
            HttpMessageHandlerMock(_apiBasePath, StepFilePathName, DefaultSubDirectory, _partNameResult, _bendingResponse);
        // Overwrite the UpdatePart
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Post,
                $"{_apiBasePath}/Parts/Update?uri={_partNameResult.First().UrlEncode()}")
            .ReturnsResponse(HttpStatusCode.BadRequest);

        var httpClient = httpMessageHandlerMock.CreateClient();

        var sut = new BySoftApi(
            httpClient,
            integrationSettingsMock.Object
        );

        // Act
        var args = new UpdatePartArgs
        {
            Description = null,
            MaterialName = string.Empty,
            BendingMachineName = string.Empty,
            CuttingMachineName = string.Empty,
            UserInfo1 = null,
            UserInfo2 = null,
            UserInfo3 = null,
            Priority = 1,
            Thickness = 1,
            RotationAllowance = null
        };
        var act = () => sut.UpdatePartAsync(_partNameResult.First(), args, CancellationToken.None);

        // Assert
        await act
            .Should().ThrowAsync<ApplicationException>()
            .WithMessage("BySoftCallFailed: Update, HTTP 400*");
    }

    [Theory]
    [InlineData("OWN-PARTS", "box://Parts/API/OWN-PARTS/step#1")]
    [InlineData("own-parts", "box://Parts/API/OWN-PARTS/step#1")]
    [InlineData("OWN PARTS+1", "box://Parts/API/OWN%20PARTS+1/step#1")]
    [InlineData("OWN-PARTS\\Buyer", "box://Parts/API/OWN-PARTS/Buyer/step#1")]
    public async Task GetUriFromPartNameFindsThePartInItsOwnFolder(string subDirectory, string uri)
    {
        var result = await PartLookup("box://Parts/API/OWN-PARTS2/step#2", uri)
            .GetUriFromPartNameAsync("step", subDirectory, false, CancellationToken.None);

        result.Should().Be(uri);
    }

    [Theory]
    [InlineData("box://Parts/API/manufacturability-check-old/step#1")]
    [InlineData("box://Parts/API/old-manufacturability-check/step#1")]
    [InlineData("box://Parts/API/manufacturability-check/Buyer/step#1")]
    [InlineData("box://Parts/manufacturability-check/step#1")]
    [InlineData("box://Parts/API/other/manufacturability-check#1")]
    public async Task GetUriFromPartNameIgnoresAPartInAnotherFolder(string uri)
    {
        var result = await PartLookup(uri).GetUriFromPartNameAsync("step", DefaultSubDirectory, false, CancellationToken.None);

        result.Should().BeNull();
    }

    [Theory]
    [InlineData("box://Parts/API/OWN-PARTS/step#1", true)]
    [InlineData("box://Parts/API/OWN-PARTS/request/step#1", true)]
    [InlineData("box://Parts/API/OWN-PARTS2/request/step#1", false)]
    [InlineData("box://Parts/API/OLD/OWN-PARTS/step#1", false)]
    public async Task GetUriFromPartNameWithSubfoldersStaysInItsOwnFolder(string uri, bool found)
    {
        var result = await PartLookup(uri).GetUriFromPartNameAsync("step", "OWN-PARTS", true, CancellationToken.None);

        result.Should().Be(found ? uri : null);
    }

    [Fact]
    public async Task GetUriFromPartNameRefusesTwoPartsInTheSameFolder()
    {
        var act = () => PartLookup("box://Parts/API/OWN-PARTS/step#1", "box://Parts/API/OWN-PARTS/step#2")
            .GetUriFromPartNameAsync("step", "OWN-PARTS", false, CancellationToken.None);

        await act.Should().ThrowAsync<ApplicationException>().WithMessage("PartNotUnique: step, 2, *#1*#2*");
    }

    [Theory]
    [InlineData("""{"Status":"Error","Message":"No lead-in."}""", "Error", "No lead-in.")]
    [InlineData("""{"status":"Ok","message":null}""", "Ok", null)]
    [InlineData("", null, null)]
    public async Task BothTechnologiesGiveTheirStatusAndMessage(string body, string? status, string? message)
    {
        foreach (var result in new[]
                 {
                     await Answers(HttpStatusCode.OK, body).SetBendingTechnologyAsync("box://part", CancellationToken.None),
                     await Answers(HttpStatusCode.OK, body).SetCuttingTechnologyAsync("box://part", CancellationToken.None)
                 })
        {
            (result?.Status, result?.Message).Should().Be((status, message));
        }
    }

    [Fact]
    public async Task DeleteNamesTheExactPart()
    {
        const string uri = "box://Parts/API/OWN-PARTS/step#1";
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.SetupRequest(HttpMethod.Post, $"{_apiBasePath}/Parts/Delete?uri={uri.UrlEncode()}").ReturnsResponse(HttpStatusCode.OK);

        await new BySoftApi(handler.CreateClient(), IntegrationSettingsMock(_bySoftIntegrationSettings).Object).DeletePartAsync(uri, CancellationToken.None);

        handler.VerifyAnyRequest(Times.Once());
    }

    [Theory]
    [InlineData("plain text", "plain text")]
    [InlineData("\"json text\"", "json text")]
    [InlineData("""{"title":"Bad request","detail":"Part is locked"}""", "Part is locked")]
    [InlineData("""{"other":1}""", "")]
    [InlineData("[1]", "")]
    public async Task ReasonOfARefusedCallIsFound(string body, string reason)
    {
        var act = () => Answers(HttpStatusCode.BadRequest, body).CheckPartAsync("box://part", CancellationToken.None);

        (await act.Should().ThrowAsync<ManufacturabilityException>()).Which.Details.Should().Equal("CheckPart", $"HTTP 400 {reason}");
    }

    [Theory]
    [InlineData(502, "\"Bad gateway\"", ManufacturabilityProblem.BySoftNotReachable)]
    [InlineData(503, "", ManufacturabilityProblem.BySoftNotReachable)]
    [InlineData(504, "", ManufacturabilityProblem.BySoftTimeout)]
    [InlineData(500, "\"Connection refused\"", ManufacturabilityProblem.BySoftCallFailed)]
    public async Task FaultOfAGatewayIsNotBlamedOnThePart(int status, string body, ManufacturabilityProblem problem)
    {
        var act = () => Answers((HttpStatusCode)status, body).CheckPartAsync("box://part", CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<ManufacturabilityException>()).Which;
        exception.Problem.Should().Be(problem);
        new ManufacturabilityMessageFormatter(MessageLanguage.Nl).Problem(exception).Should().NotContain("gateway");
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    public async Task AnswerThatCannotBeReadIsNoVerdict(string body)
    {
        var act = () => Answers(HttpStatusCode.OK, body).CheckPartAsync("box://part", CancellationToken.None);

        (await act.Should().ThrowAsync<ManufacturabilityException>()).Which.Problem.Should().Be(ManufacturabilityProblem.BySoftCallFailed);
    }

    private BySoftApi Answers(HttpStatusCode status, string body)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.SetupAnyRequest().ReturnsResponse(status, body, "application/json");
        return new BySoftApi(handler.CreateClient(), IntegrationSettingsMock(_bySoftIntegrationSettings).Object);
    }

    private BySoftApi PartLookup(params string[] uris)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.SetupAnyRequest().ReturnsResponse(JsonConvert.SerializeObject(uris), "application/json");
        return new BySoftApi(handler.CreateClient(), IntegrationSettingsMock(_bySoftIntegrationSettings).Object);
    }

    private static Mock<IOptions<BySoftIntegrationSettings>> IntegrationSettingsMock(
        BySoftIntegrationSettings bySoftIntegrationSettings)
    {
        var integrationSettingsMock = new Mock<IOptions<BySoftIntegrationSettings>>();
        integrationSettingsMock
            .Setup(x => x.Value)
            .Returns(bySoftIntegrationSettings);
        return integrationSettingsMock;
    }

    private static Mock<HttpMessageHandler> HttpMessageHandlerMock(string apiBasePath, string stepFilePathName, string subDirectory,
        List<string> partNameResult,
        SetTechnologyResponse bendingResponse, HttpStatusCode importPartStatusCode = HttpStatusCode.OK,
        string importPartResponseContent = "")
    {
        var httpMessageHandlerMock = new Mock<HttpMessageHandler>();
        // First the general response for the requests that should return OK
        httpMessageHandlerMock
            .SetupAnyRequest()
            .ReturnsResponse(HttpStatusCode.OK);

        //http://localhost:12345/api/v1/Parts/ImportPart
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Post,
                $"{apiBasePath}/Parts/ImportPart?path={stepFilePathName.UrlEncode()}&subdirectory={subDirectory.UrlEncode()}")
            .ReturnsResponse(importPartStatusCode, importPartResponseContent);

        // Part name is the name of the step file without extension
        var partName = Path.GetFileNameWithoutExtension(stepFilePathName);
        var partNameResultJson = JsonConvert.SerializeObject(partNameResult);
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Get, $"{apiBasePath}/Parts/GetPartUris?name={partName.EscapeUriString()}")
            .ReturnsResponse(partNameResultJson, "application/json");

        // Update
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Post,
                $"{apiBasePath}/Parts/Update?uri={partNameResult.First().UrlEncode()}")
            .ReturnsResponse(HttpStatusCode.OK);

        // Bending tech
        var bendingResponseJson = JsonConvert.SerializeObject(bendingResponse);
        httpMessageHandlerMock
            .SetupRequest(HttpMethod.Post,
                $"{apiBasePath}/Parts/SetBendingTechnology?uri={partNameResult.First().UrlEncode()}&calculateDeduction=true")
            .ReturnsResponse(bendingResponseJson, "application/json");

        return httpMessageHandlerMock;
    }
}
