using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using FluentAssertions;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Integration.Extensions;
using QF.BySoft.LocalData;
using QF.BySoft.Manufacturability;
using QF.BySoft.Tests.Util;
using Versioned.ExternalDataContracts.Contracts.Resource;
using Versioned.ExternalDataContracts.Enums;
using Xunit;
using Xunit.Abstractions;

namespace QF.BySoft.Tests;

/// <summary>
///     The whole check as the program registers it, with the example workbooks. Only the network is replaced
/// </summary>
public class ManufacturabilityRequestProcessorTests : IDisposable
{
    private const string Machine = "1f6e27ad-ea89-404b-94c3-32efaf8deb4b"; // in the example MachineMapping.xlsx
    private static readonly string s_partName = $"{CheckBuilder.PartTypeId}_step";

    private readonly string _root = TestDirectory.Create();
    private readonly BySoftServer _bySoft = new();
    private readonly LogCollector _logs = new();
    private readonly List<string> _feedback = [];
    private readonly BySoftIntegrationSettings _settings = SettingsBuilder.GetBySoftIntegrationSettings();
    private readonly ServiceProvider _services;
    private readonly ITestOutputHelper _output;

    public ManufacturabilityRequestProcessorTests(ITestOutputHelper output)
    {
        _output = output;
        _settings.DefaultGeometryFileNameFormat = "{PartTypeId}_{PartNameWithoutExtension}{OriginalFileNameExtension}";

        var services = new ServiceCollection();
        services.AddLogging(x => x.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs));
        services.AddSingleton(Options.Create(_settings));
        services.AddManufacturabilityCheck();
        services.AddSingleton(new ExcelWorkbookReader(AppContext.BaseDirectory));
        services.ConfigureHttpClientDefaults(x => x.ConfigurePrimaryHttpMessageHandler(() => _bySoft));
        _services = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("SetBendingTechnology", MessageLanguage.En, "BySoft cannot calculate the bending of this part: 'Unable to create the bending sequence'. Change the part")]
    [InlineData("SetBendingTechnology", MessageLanguage.Nl, "BySoft kan het zetten van dit onderdeel niet berekenen: 'Unable to create the bending sequence'. Pas het onderdeel")]
    [InlineData("SetCuttingTechnology", MessageLanguage.En, "BySoft cannot calculate the cutting of this part: 'Unable to create the bending sequence'. Change the part")]
    [InlineData("SetCuttingTechnology", MessageLanguage.Nl, "BySoft kan het snijden van dit onderdeel niet berekenen: 'Unable to create the bending sequence'. Pas het onderdeel")]
    public async Task ErrorOfATechnologyReachesTheUser(string call, MessageLanguage language, string expected)
    {
        _settings.MessageLanguage = language;
        _bySoft.Answers[call] = _ => Json(new
        {
            Status = "Error", Message = "Vendor.Cam.TechnologyException: Unable to create the bending sequence.\r\n   at Vendor.Cam.Technology.Set(Part part) in C:\\build\\Technology.cs:line 42"
        });

        var response = await CompletedAsync(false);

        response.EventLogs.Should().ContainSingle(x => x.Level == EventLogLevel.Error).Which.Message.Should().StartWith(expected);
        response.ExternalKey.Should().Be(s_partName);
#pragma warning disable CS0612 // Obsolete without a successor in this version of the package
        response.WorkingStepKey.PrimaryWorkingStep.Should().Be(WorkingStepTypeV1.SheetBending);
#pragma warning restore CS0612
    }

    [Theory]
    [InlineData(MessageLanguage.En, "BySoft check OK: part step can be made.")]
    [InlineData(MessageLanguage.Nl, "BySoft-controle OK: onderdeel step is maakbaar.")]
    public async Task GoodPartGivesOneShortLine(MessageLanguage language, string expected)
    {
        _settings.MessageLanguage = language;

        var response = await CompletedAsync(true);

        response.EventLogs.Should().ContainSingle().Which.Message.Should().Be(expected);
        _bySoft.Calls.Should().Equal("GetPartUris", "ImportPart", "GetPartUris", "Info", "Update", "SetBendingTechnology", "SetCuttingTechnology", "CheckPart");
        _feedback.Should().HaveCount(2);
        Directory.GetFiles(_root).Should().Equal(Path.Combine(_root, $"{s_partName}.step"));
    }

    [Fact]
    public async Task WorkbooksAreParsedOnceForAllChecks()
    {
        var workbooks = _services.GetRequiredService<ExcelWorkbookReader>();
        await CompletedAsync(true);
        var (machines, materials) = (workbooks.ReadRows("MachineMapping.xlsx"), workbooks.ReadRows("MaterialMapping.xlsx"));

        await CompletedAsync(true);

        workbooks.ReadRows("MachineMapping.xlsx").Should().BeSameAs(machines);
        workbooks.ReadRows("MaterialMapping.xlsx").Should().BeSameAs(materials);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task SignatureOfTheDrawingIsNeverLoggedOrAnswered(HttpStatusCode status)
    {
        _bySoft.Answers["part.step"] = _ => new HttpResponseMessage(status) { Content = new StringContent("geometry") };

        var outcome = await ProcessAsync();

        outcome.Status.Should().Be(status == HttpStatusCode.OK ? ManufacturabilityStatus.Completed : ManufacturabilityStatus.Failed);
        _logs.Lines.Should().NotBeEmpty();
        _logs.Lines.Concat(outcome.Response!.EventLogs.Select(x => x.Message)).Should().NotContain(x => x.Contains("secret-signature") || x.Contains("example.invalid"));
    }

    [Fact]
    public async Task ReasonsOfTheCheckAreCauseAndAction()
    {
        _settings.MessageLanguage = MessageLanguage.Nl;
        _settings.WarningsAsErrors = ["CONTOUREN in inloopzone"];
        _bySoft.Answers["CheckPart"] = _ => Json(new
        {
            state = "WarningFound",
            cuttingDetails = new[] { new { state = "WarningFound", description = "Machining time" } },
            bendingDetails = new[] { new { state = "WarningFound", description = "Contouren in inloopzone" } }
        });

        var response = await CompletedAsync(false);

        response.EventLogs.Select(x => (x.Level, x.Message)).Should().Equal(
            (EventLogLevel.Warning, "BySoft meldt 'Machining time' bij snijden. Controleer dit in BySoft CAM."),
            (EventLogLevel.Error, "Een gat of uitsparing zit te dicht bij een zetting. Zet die verder van de buiglijn. (BySoft: Contouren in inloopzone)"));
    }

    [Fact]
    public async Task SecondRequestForAPartWaitsForTheFirst()
    {
        using var finish = new SemaphoreSlim(0);
        _bySoft.Hold = finish;

        var first = ProcessAsync();
        var second = await ProcessAsync();
        finish.Release();
        _bySoft.Hold = null;

        second.Should().Be(new ManufacturabilityOutcome(ManufacturabilityStatus.Duplicate, null));
        (await first).Status.Should().Be(ManufacturabilityStatus.Completed);
        (await ProcessAsync()).Status.Should().Be(ManufacturabilityStatus.Completed, "the part is free again");
    }

    [Fact]
    public async Task InchMachineGetsNoThicknessThatIsAlreadyRight()
    {
        _settings.MachineUnitOfMeasurement = "inch";
        _bySoft.Thickness = 3 / 25.4;

        await CompletedAsync(true);

        _bySoft.Update.Should().NotContain("Thickness");
    }

    [Fact]
    public async Task FaultsGiveACauseWithoutTechnicalText()
    {
        _bySoft.Answers["ImportPart"] = _ => throw new HttpRequestException("Connection refused (localhost:56111)");
        await FaultAsync(ManufacturabilityStatus.Failed, "BySoft cannot be reached. Check that the BySoft CAM API is running and check again.");

        _bySoft.Answers["ImportPart"] = _ => throw new TaskCanceledException("The request was canceled", new TimeoutException());
        await FaultAsync(ManufacturabilityStatus.Failed, "BySoft gave no answer in time (ImportPart). Check whether BySoft is busy and check again.");

        _bySoft.Answers["ImportPart"] = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            { Content = new StringContent("System.IO.FileNotFoundException: File is locked\r\n   at Vendor.Import(String path)") };
        await FaultAsync(ManufacturabilityStatus.Failed, "BySoft could not carry out step ImportPart (HTTP 500 File is locked). Check the part in BySoft CAM and check again.");

        _settings.MachineUnitOfMeasurement = "wrong";
        await FaultAsync(ManufacturabilityStatus.Failed, "The BySoft check has an unknown unit 'wrong'. Set MachineUnitOfMeasurement to mm or inch.");
    }

    [Fact]
    public async Task RequestThatHasToChangeIsRefused()
    {
        var outcome = await ProcessAsync(token: "unobtainium");

        outcome.Status.Should().Be(ManufacturabilityStatus.Refused);
        outcome.Response!.ExternalKey.Should().Be(s_partName);
        outcome.Response.EventLogs.Single().Message.Should().Be("Material 'unobtainium' is not linked to a BySoft material. Add it to MaterialMapping.xlsx and check again.");
        _bySoft.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task StoppedCheckGivesNoResponse()
    {
        using var stop = new CancellationTokenSource();
        _bySoft.Answers["Info"] = _ =>
        {
            stop.Cancel();
            throw new OperationCanceledException();
        };

        await this.Awaiting(x => x.ProcessAsync(cancellationToken: stop.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    private async Task FaultAsync(ManufacturabilityStatus status, string message)
    {
        var outcome = await ProcessAsync();
        outcome.Status.Should().Be(status);
        outcome.Response!.IsManufacturable.Should().BeFalse();
        outcome.Response.EventLogs.Should().ContainSingle().Which.Message.Should().Be(message);
    }

    private async Task<RequestManufacturabilityCheckOfPartTypeMessageResponse> CompletedAsync(bool manufacturable)
    {
        var outcome = await ProcessAsync();
        outcome.Status.Should().Be(ManufacturabilityStatus.Completed);
        outcome.Response!.IsManufacturable.Should().Be(manufacturable);
        foreach (var log in outcome.Response.EventLogs)
        {
            _output.WriteLine($"[{_settings.MessageLanguage}] {log.Level}: {log.Message}");
            log.Message.Should().NotContainAny("Exception", " at ", "line 42", "\n");
        }

        return outcome.Response;
    }

    private Task<ManufacturabilityOutcome> ProcessAsync(string token = "AlMg3", CancellationToken cancellationToken = default)
    {
        var request = RequestBuilder.GetRequest(CheckBuilder.ProjectId, CheckBuilder.PartTypeId, new Uri("https://example.invalid/part.step?sig=secret-signature"),
            Guid.Parse(Machine), "article-1", [token], 3);
#pragma warning disable CS0612 // Obsolete without a successor in this version of the package
        request.WorkingStepKey = new WorkingStepKeyV1(WorkingStepTypeV1.SheetBending, WorkingStepTypeV1.SheetBending);
#pragma warning restore CS0612
        return _services.GetRequiredService<ManufacturabilityRequestProcessor>().ProcessAsync(request, "REQUEST", () => _root, (feedback, _) =>
        {
            _feedback.Add(feedback.Message);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    /// <summary>
    ///     The calls of the BySoft CAM API v1 that the check makes, with one part in memory
    /// </summary>
    private sealed class BySoftServer : HttpMessageHandler
    {
        private string? _partUri;
        private string _key = "";

        public Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Answers { get; } = [];
        public List<string> Calls { get; } = [];
        public SemaphoreSlim? Hold { get; set; }
        public double Thickness { get; set; } = 3;
        public string Update { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Hold is { } hold)
            {
                await hold.WaitAsync(cancellationToken);
                hold.Release();
            }

            var call = request.RequestUri!.Segments[^1];
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (call != "part.step")
            {
                Calls.Add(call);
            }

            if (Answers.TryGetValue(call, out var answer))
            {
                return answer(request);
            }

            switch (call)
            {
                case "part.step":
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ISO-10303-21;") };
                case "GetPartUris":
                    return Json(_partUri is null ? [] : new[] { _partUri });
                case "ImportPart":
                    File.Exists(query["path"]).Should().BeTrue();
                    _partUri = $"box://Parts/API/{query["subdirectory"]!.Replace('\\', '/')}/{Path.GetFileNameWithoutExtension(query["path"])}#1";
                    return new HttpResponseMessage(HttpStatusCode.OK);
                case "Info":
                    return Json(new { name = "part", description = "", userInfo1 = "", userInfo2 = "", userInfo3 = _key, materialName = "", thickness = Thickness, cuttingMachineName = "", bendingMachineName = "" });
                case "Update":
                    Update = await request.Content!.ReadAsStringAsync(cancellationToken);
                    _key = CheckBuilder.Key;
                    return Json(new { });
                case "SetBendingTechnology" or "SetCuttingTechnology":
                    return Json(new { Status = "Ok", Message = "" });
                case "CheckPart":
                    return Json(new { state = "Ok", geometryDetails = Array.Empty<object>() });
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }
    }

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        public IEnumerable<string> Lines => _lines;
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state as IEnumerable<KeyValuePair<string, object?>> ?? [];
            _lines.Enqueue($"{formatter(state, exception)} {string.Join(' ', values.Select(x => x.Value))} {exception}");
        }

        public void Dispose()
        {
        }
    }
}
