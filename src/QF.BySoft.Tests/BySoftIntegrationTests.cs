using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MetalHeaven.Agent.Shared.External.Classes;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Contrib.HttpClient;
using QF.BySoft.Entities;
using QF.BySoft.Integration.Features.AgentOutputFile;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Interfaces;
using QF.BySoft.Manufacturability.Models;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

public class BySoftIntegrationTests : IDisposable
{
    private readonly string _root = TestDirectory.Create();
    private readonly ExternalAgentMessageSerializationHelper _serializer = new();
    private readonly Mock<IBySoftManufacturabilityCheck> _check = new();
    private static readonly BySoftCheckResult s_approval = new("box://part", new UpdatePartArgs
    {
        Description = null, UserInfo1 = null, UserInfo2 = null, UserInfo3 = null, MaterialName = "", CuttingMachineName = null, BendingMachineName = null, Priority = 1, RotationAllowance = null
    }, false, null, new SetTechnologyResponse { Status = "Ok" }, new CheckPartResponse { State = "Ok" });
    private readonly Guid _partTypeId = Guid.Parse("6703290c-5684-4e3e-80e4-8b33af25c25b");

    private readonly InFlightRequests _inFlight = new();
    private readonly Lazy<AgentReplyOutbox> _outbox;
    private HttpStatusCode _download = HttpStatusCode.OK;

    public BySoftIntegrationTests()
    {
        _outbox = new(() => new AgentReplyOutbox(Options.Create(Settings), Mock.Of<ILogger<AgentReplyOutbox>>()));
    }

    private BySoftIntegrationSettings Settings
    {
        get
        {
            var settings = SettingsBuilder.GetBySoftIntegrationSettings();
            settings.RootDirectory = _root;
            return settings;
        }
    }

    private string Input => Path.Combine(_root, Constants.IntegrationName, "Input");
    private string Staging => Path.Combine(_root, Constants.IntegrationName, ".staging");
    private string Output => Directory.CreateDirectory(Path.Combine(_root, Constants.IntegrationName, "Output")).FullName;
    private string ReplyFile => Path.Combine(Input, $"{_partTypeId}.json");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task UnreadReplyIsKeptAndTheNextOneWaits()
    {
        SetupCheck(checkFails: false);
        await HandleRequestAsync();
        SetupCheck(checkFails: true);

        await HandleRequestAsync("second.json");

        ReadReply().IsManufacturable.Should().BeTrue("the agent has not read it yet");
        File.Delete(ReplyFile);
        _outbox.Value.Deliver();
        ReadReply().IsManufacturable.Should().BeFalse();
        Directory.GetFiles(Input).Should().Equal(ReplyFile);
        Directory.GetFiles(Staging).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "Error")]
    [InlineData(true, "Processed")]
    public async Task FailedArchiveChangesNoReplyAndIsTriedAgain(bool manufacturable, string archive)
    {
        SetupCheck(checkFails: !manufacturable);
        var blocked = Path.Combine(Output, archive);
        await File.WriteAllTextAsync(blocked, "in the way");

        await HandleRequestAsync();
        await HandleAsync(Path.Combine(Output, "request.json"));

        ReadReply().IsManufacturable.Should().Be(manufacturable);
        _check.Invocations.Should().HaveCount(1, "an answered request is not checked again");
        File.Delete(blocked);
        File.Delete(ReplyFile);
        _outbox.Value.Deliver();
        Directory.GetFiles(blocked).Should().ContainSingle();
        Directory.GetFiles(Input).Should().BeEmpty("the request is answered once");
        Directory.GetFiles(Staging).Should().BeEmpty();
    }

    [Fact]
    public async Task ReplyWaitsWhileInputIsNotAvailable()
    {
        SetupCheck(checkFails: false);
        Directory.CreateDirectory(Path.GetDirectoryName(Input)!);
        await File.WriteAllTextAsync(Input, "in the way");

        await HandleRequestAsync();

        Directory.GetFiles(Path.Combine(Output, "Processed")).Should().ContainSingle();
        File.Delete(Input);
        _outbox.Value.Deliver();
        ReadReply().IsManufacturable.Should().BeTrue();
    }

    [Fact]
    public async Task RequestThatIsStillWrittenIsReadWhenItIsComplete()
    {
        SetupCheck(checkFails: false);
        var request = await SampleAsync();
        var requestFile = Path.Combine(Output, "slow.json");
        await File.WriteAllTextAsync(requestFile, request[..(request.Length / 2)]);

        var handling = HandleAsync(requestFile);
        await Task.Delay(300);
        await File.WriteAllTextAsync(requestFile, request);
        await handling;

        ReadReply().IsManufacturable.Should().BeTrue();
    }

    [Fact]
    public async Task RequestThatMayNotBeReadGoesToError()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var requestFile = Path.Combine(Output, "locked.json");
        await File.WriteAllTextAsync(requestFile, await SampleAsync());
        File.SetUnixFileMode(requestFile, UnixFileMode.None);

        await HandleAsync(requestFile);

        File.Exists(requestFile).Should().BeFalse();
        Directory.GetFiles(Path.Combine(Output, "Error")).Should().ContainSingle();
    }

    [Fact]
    public async Task CancelledRequestGetsNoReplyAndStaysForTheNextStart()
    {
        using var stop = new CancellationTokenSource();
        _check.Setup(x => x.CheckAsync(It.IsAny<RequestManufacturabilityCheckOfPartTypeMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ReportFeedback>(), It.IsAny<CancellationToken>()))
            .Returns(async (RequestManufacturabilityCheckOfPartTypeMessage _, string _, string _, ReportFeedback _, CancellationToken token) =>
            {
                await stop.CancelAsync();
                token.ThrowIfCancellationRequested();
                return null!;
            });
        var requestFile = Path.Combine(Output, "request.json");
        await File.WriteAllTextAsync(requestFile, await SampleAsync());

        var act = () => HandleAsync(requestFile, stop.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(requestFile).Should().BeTrue();
        File.Exists(ReplyFile).Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task FailedDownloadIsReportedWithoutTheSignedAddress(HttpStatusCode status)
    {
        _download = status;
        var requestFile = Path.Combine(Output, "request.json");
        await File.WriteAllTextAsync(requestFile, (await SampleAsync()).Replace("/part.step", "/part.step?sig=secret"));

        await HandleAsync(requestFile);

        ReadReply().EventLogs.Should().ContainSingle().Which.Message.Should().Contain($"The drawing could not be downloaded from QuotationFactory (HTTP {(int)status})").And.NotContain("secret");
        _check.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task NewerRequestForAPartComesAfterTheOneThatIsChecked()
    {
        var finish = new TaskCompletionSource<BySoftCheckResult>();
        _check.Setup(x => x.CheckAsync(It.IsAny<RequestManufacturabilityCheckOfPartTypeMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ReportFeedback>(), It.IsAny<CancellationToken>()))
            .Returns(finish.Task);
        foreach (var file in new[] { "request.json", "newer.json" })
        {
            await File.WriteAllTextAsync(Path.Combine(Output, file), await SampleAsync());
        }

        var first = HandleAsync(Path.Combine(Output, "request.json"));
        var newer = HandleAsync(Path.Combine(Output, "newer.json"));
        SpinWait.SpinUntil(() => _check.Invocations.Count > 0, TimeSpan.FromSeconds(10));
        await Task.Delay(300);
        _check.Invocations.Should().ContainSingle("one part is checked once at a time");
        finish.SetResult(s_approval);
        await Task.WhenAll(first, newer).WaitAsync(TimeSpan.FromSeconds(10));

        _check.Invocations.Should().HaveCount(2);
        Directory.GetFiles(Path.Combine(Output, "Processed")).Select(Path.GetFileName).Should().BeEquivalentTo("request.json", "newer.json");
    }

    [Fact]
    public async Task FolderForTheDrawingThatCannotBeUsedGivesAnAnswer()
    {
        await File.WriteAllTextAsync(Path.Combine(Output, "Step"), "in the way");

        await HandleRequestAsync();

        ReadReply().IsManufacturable.Should().BeFalse();
    }

    [Fact]
    public async Task ErrorResponseUsesTheSameSerializerAsAResult()
    {
        SetupCheck(checkFails: true);

        await HandleRequestAsync();

        var json = await File.ReadAllTextAsync(Path.Combine(Input, $"{_partTypeId}.json"));
        var response = _serializer.FromJson(json).Should().BeOfType<RequestManufacturabilityCheckOfPartTypeMessageResponse>().Subject;
        string.Equals(json, _serializer.ToJson(response)).Should().BeTrue();
        response.IsManufacturable.Should().BeFalse();
        response.EventLogs.Should().ContainSingle().Which.Message.Should().Contain("unexpected fault").And.NotContain("BySoft says no");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryFileWithARepeatedNameIsKept(bool copy)
    {
        var archive = Path.Combine(_root, "archive");
        var source = Path.Combine(_root, "request.json");
        for (var i = 0; i < 4; i++)
        {
            await File.WriteAllTextAsync(source, $"request {i}");
            await Task.Run(() => copy ? source.CopyFileToDirectory(archive) : source.MoveFileToDirectory(archive)).WaitAsync(TimeSpan.FromSeconds(5));
        }

        Directory.GetFiles(archive).Select(File.ReadAllText).Should().BeEquivalentTo("request 0", "request 1", "request 2", "request 3");
    }

    private void SetupCheck(bool checkFails)
    {
        var setup = _check.Setup(x => x.CheckAsync(
            It.IsAny<RequestManufacturabilityCheckOfPartTypeMessage>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ReportFeedback>(), It.IsAny<CancellationToken>()));
        if (checkFails)
        {
            setup.ThrowsAsync(new ApplicationException("BySoft says no"));
            return;
        }

        setup.ReturnsAsync(s_approval);
    }

    private async Task HandleRequestAsync(string fileName = "request.json")
    {
        var requestFile = Path.Combine(Output, fileName);
        await File.WriteAllTextAsync(requestFile, await SampleAsync());
        await HandleAsync(requestFile);
    }

    // The 2021 sample repeats $id values, which the current reader refuses; nothing refers to them
    private static async Task<string> SampleAsync()
    {
        var sample = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "manufacturabilityRequest.json"));
        return Regex.Replace(sample, "\"\\$id\": \"\\d+\",", "");
    }

    private Task HandleAsync(string requestFile, CancellationToken cancellationToken = default)
    {
        var download = new Mock<HttpMessageHandler>();
        download.SetupAnyRequest().ReturnsResponse(_download, "geometry");
        var builder = new CheckBuilder();
        var processor = new ManufacturabilityRequestProcessor(
            builder.Naming, new GeometryDownloader(download.CreateClient()), _check.Object, builder.Responses, _inFlight, Mock.Of<ILogger<ManufacturabilityRequestProcessor>>());
        return new Integration.Features.BySoftIntegration.BySoftIntegration(
            Mock.Of<ILogger<Integration.Features.BySoftIntegration.BySoftIntegration>>(), processor, _serializer, Options.Create(Settings), _outbox.Value)
            .HandleManufacturabilityCheckRequestAsync(requestFile, cancellationToken);
    }

    private RequestManufacturabilityCheckOfPartTypeMessageResponse ReadReply()
    {
        return _serializer.FromJson(File.ReadAllText(ReplyFile)).Should().BeOfType<RequestManufacturabilityCheckOfPartTypeMessageResponse>().Subject;
    }
}
