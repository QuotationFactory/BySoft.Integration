using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Interfaces;
using QF.BySoft.Manufacturability.Models;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

/// <summary>
///     Which part in BySoft the check may use, and that it changes no other
/// </summary>
public class BySoftManufacturabilityCheckTests
{
    private const string SubDirectory = "manufacturability-check";
    private const string RequestId = "request-id";
    private const string PartUri = "box://Parts/API/manufacturability-check/step";
    private static readonly string s_importDirectory = Path.Combine(SubDirectory, RequestId);
    private static readonly string s_geometryFile = Path.Combine("Step", "step.step");
    private readonly CheckBuilder _builder = new();

    [Fact]
    public async Task NewPartIsImportedIntoTheFolderOfItsRequest()
    {
        var api = NewPart();

        var result = await CheckAsync(api);

        result.PartUri.Should().Be(PartUri);
        api.Verify(x => x.ImportPartAsync(s_geometryFile, s_importDirectory, It.IsAny<CancellationToken>()), Times.Once);
        VerifyChanged(api, Times.Once());
    }

    [Fact]
    public async Task ImportThatGivesNoPartIsReported()
    {
        var api = NewPart();
        api.Setup(x => x.GetUriFromPartNameAsync("step", s_importDirectory, false, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

        await RefusedAsync(api, ManufacturabilityProblem.PartNotImported);
    }

    [Fact]
    public async Task InvalidRequestCreatesNoPart()
    {
        _builder.Material = "";
        var api = NewPart();

        await RefusedAsync(api, ManufacturabilityProblem.MaterialNotMapped);

        api.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingPartIsChangedOnlyByTheUriThatWasChecked()
    {
        var api = ExistingPart(CheckBuilder.Key);

        await CheckAsync(api);

        api.Invocations.Count(x => x.Method.Name == nameof(IBySoftApi.GetUriFromPartNameAsync)).Should().Be(1, "a second search by name can find another part");
        VerifyImported(api, Times.Never());
        VerifyChanged(api, Times.Once());
    }

    [Fact]
    public async Task OwnPartIsReplacedWhenAlwaysImportGeometryIsTrue()
    {
        _builder.Settings.AlwaysImportGeometry = true;
        const string importedUri = $"{PartUri}#new";
        var api = ExistingPart(CheckBuilder.Key);
        api.Setup(x => x.GetUriFromPartNameAsync("step", s_importDirectory, false, It.IsAny<CancellationToken>())).ReturnsAsync(importedUri);
        api.Setup(x => x.GetPartInfoAsync(importedUri, It.IsAny<CancellationToken>())).ReturnsAsync(Part(""));
        api.Setup(x => x.CheckPartAsync(importedUri, It.IsAny<CancellationToken>())).ReturnsAsync(new CheckPartResponse { State = "Ok" });

        (await CheckAsync(api)).PartUri.Should().Be(importedUri);

        VerifyDeleted(api, Times.Once());
        api.Verify(x => x.DeletePartAsync(PartUri, It.IsAny<CancellationToken>()), Times.Once);
        VerifyImported(api, Times.Once());
    }

    [Theory]
    [InlineData("", ManufacturabilityProblem.PartWithoutKey)]
    [InlineData("key: [other]", ManufacturabilityProblem.PartOfAnotherProject)]
    public async Task PartOfSomeoneElseIsNeverDeleted(string key, ManufacturabilityProblem problem)
    {
        _builder.Settings.AlwaysImportGeometry = true;
        _builder.Settings.SavePartInBySoft = false;
        var api = ExistingPart(key);

        await RefusedAsync(api, problem);

        VerifyDeleted(api, Times.Never());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartIsDeletedAfterTheCheckUnlessItIsSaved(bool save)
    {
        _builder.Settings.SavePartInBySoft = save;
        var api = NewPart();

        await CheckAsync(api);

        VerifyDeleted(api, save ? Times.Never() : Times.Once());
        api.Verify(x => x.DeletePartAsync(PartUri, It.IsAny<CancellationToken>()), save ? Times.Never() : Times.Once());
    }

    [Theory]
    [InlineData("key: [other]")]
    [InlineData("key: [97f3a2bc-5862-463b-9cdd-0e4005be86ba_6703290c-5684-4e3e-80e4-8b33af25c25b]")]
    [InlineData("text of an operator")]
    public async Task ExistingPartWithAnotherKeyIsRefused(string key)
    {
        await RefusedAsync(ExistingPart(key), ManufacturabilityProblem.PartOfAnotherProject);
    }

    [Fact]
    public async Task ImportOfAStoppedRunIsFinishedByTheSameRequest()
    {
        var api = ExistingPart("");
        api.Setup(x => x.GetUriFromPartNameAsync("step", s_importDirectory, false, It.IsAny<CancellationToken>())).ReturnsAsync(PartUri);

        await CheckAsync(api);

        VerifyImported(api, Times.Never());
        api.Verify(x => x.UpdatePartAsync(PartUri, It.Is<UpdatePartArgs>(args => args.UserInfo3 == CheckBuilder.Key), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FailedUpdateRemovesTheNewPartSoThatTheNextRequestIsNotBlocked()
    {
        var api = NewPart();
        api.Setup(x => x.UpdatePartAsync(PartUri, It.IsAny<UpdatePartArgs>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ManufacturabilityException(ManufacturabilityProblem.BySoftCallFailed, "Update", "unknown material"));
        var exists = false;
        api.Setup(x => x.ImportPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Callback(() => exists = true).Returns(Task.CompletedTask);
        api.Setup(x => x.DeletePartAsync(PartUri, It.IsAny<CancellationToken>())).Callback(() => exists = false).Returns(Task.CompletedTask);
        api.Setup(x => x.GetUriFromPartNameAsync("step", SubDirectory, true, It.IsAny<CancellationToken>())).ReturnsAsync(() => exists ? PartUri : null);

        (await this.Awaiting(x => x.CheckAsync(api)).Should().ThrowAsync<ManufacturabilityException>()).Which.Problem.Should().Be(ManufacturabilityProblem.BySoftCallFailed);
        VerifyDeleted(api, Times.Once());

        api.Setup(x => x.UpdatePartAsync(PartUri, It.IsAny<UpdatePartArgs>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        const string correctedRequest = "corrected-request";
        api.Setup(x => x.GetUriFromPartNameAsync("step", Path.Combine(SubDirectory, correctedRequest), false, It.IsAny<CancellationToken>())).ReturnsAsync(PartUri);
        (await CheckAsync(api, correctedRequest)).PartUri.Should().Be(PartUri);
    }

    [Fact]
    public async Task FailedCleanupIsLoggedAndDoesNotHideTheErrorOfTheUpdate()
    {
        var logger = new Mock<ILogger<BySoftManufacturabilityCheck>>();
        _builder.Logger = logger.Object;
        var api = NewPart();
        var updateError = new ManufacturabilityException(ManufacturabilityProblem.BySoftCallFailed, "Update", "unknown material");
        var cleanupError = new ManufacturabilityException(ManufacturabilityProblem.BySoftNotReachable);
        api.Setup(x => x.UpdatePartAsync(PartUri, It.IsAny<UpdatePartArgs>(), It.IsAny<CancellationToken>())).ThrowsAsync(updateError);
        api.Setup(x => x.DeletePartAsync(PartUri, It.IsAny<CancellationToken>())).ThrowsAsync(cleanupError);

        (await this.Awaiting(x => x.CheckAsync(api)).Should().ThrowAsync<ManufacturabilityException>()).Which.Should().BeSameAs(updateError);

        VerifyDeleted(api, Times.Once());
        logger.Verify(x => x.Log(LogLevel.Warning, It.IsAny<EventId>(), It.Is<It.IsAnyType>((state, _) => $"{state}".Contains(PartUri)), cleanupError,
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task FailedUpdateKeepsAPartThatAlreadyHadItsKey()
    {
        var api = ExistingPart(CheckBuilder.Key);
        api.Setup(x => x.UpdatePartAsync(PartUri, It.IsAny<UpdatePartArgs>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ManufacturabilityException(ManufacturabilityProblem.BySoftCallFailed, "Update", "unknown material"));

        await this.Awaiting(x => x.CheckAsync(api)).Should().ThrowAsync<ManufacturabilityException>();

        VerifyDeleted(api, Times.Never());
    }

    [Fact]
    public async Task PartWithoutKeyThatThisRequestDidNotImportIsRefused()
    {
        var api = ExistingPart("");

        await RefusedAsync(api, ManufacturabilityProblem.PartWithoutKey);

        VerifyImported(api, Times.Never());
    }

    [Fact]
    public async Task PartWithAKeyInTheImportFolderIsRefusedAfterTheImport()
    {
        var api = NewPart();
        api.Setup(x => x.GetPartInfoAsync(PartUri, It.IsAny<CancellationToken>())).ReturnsAsync(Part(CheckBuilder.Key));

        await RefusedAsync(api, ManufacturabilityProblem.PartOfAnotherProject);
    }

    private Task<BySoftCheckResult> CheckAsync(Mock<IBySoftApi> api, string requestId = RequestId)
    {
        return _builder.Check(api.Object).CheckAsync(CheckBuilder.Request(), s_geometryFile, requestId, (_, _) => Task.CompletedTask, CancellationToken.None);
    }

    private async Task RefusedAsync(Mock<IBySoftApi> api, ManufacturabilityProblem problem)
    {
        (await this.Awaiting(x => x.CheckAsync(api)).Should().ThrowAsync<ManufacturabilityException>()).Which.Problem.Should().Be(problem);
        VerifyChanged(api, Times.Never());
    }

    private static void VerifyImported(Mock<IBySoftApi> api, Times times)
    {
        api.Verify(x => x.ImportPartAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), times);
    }

    private static void VerifyDeleted(Mock<IBySoftApi> api, Times times)
    {
        api.Verify(x => x.DeletePartAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), times);
    }

    private static void VerifyChanged(Mock<IBySoftApi> api, Times times)
    {
        api.Verify(x => x.UpdatePartAsync(It.IsAny<string>(), It.IsAny<UpdatePartArgs>(), It.IsAny<CancellationToken>()), times);
        api.Verify(x => x.SetBendingTechnologyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), times);
        api.Verify(x => x.SetCuttingTechnologyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), times);
    }

    private static Mock<IBySoftApi> NewPart()
    {
        var api = new Mock<IBySoftApi>();
        api.Setup(x => x.GetUriFromPartNameAsync("step", SubDirectory, true, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        api.Setup(x => x.GetUriFromPartNameAsync("step", s_importDirectory, false, It.IsAny<CancellationToken>())).ReturnsAsync(PartUri);
        api.Setup(x => x.GetPartInfoAsync(PartUri, It.IsAny<CancellationToken>())).ReturnsAsync(Part(""));
        api.Setup(x => x.CheckPartAsync(PartUri, It.IsAny<CancellationToken>())).ReturnsAsync(new CheckPartResponse { State = "Ok" });
        return api;
    }

    private static Mock<IBySoftApi> ExistingPart(string key)
    {
        var api = NewPart();
        api.Setup(x => x.GetUriFromPartNameAsync("step", SubDirectory, true, It.IsAny<CancellationToken>())).ReturnsAsync(PartUri);
        api.Setup(x => x.GetUriFromPartNameAsync("step", s_importDirectory, false, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);
        api.Setup(x => x.GetPartInfoAsync(PartUri, It.IsAny<CancellationToken>())).ReturnsAsync(Part(key));
        return api;
    }

    private static PartInfo Part(string key)
    {
        return new PartInfo
        {
            Name = "another name", Description = null, UserInfo1 = null, UserInfo2 = null, UserInfo3 = key, MaterialName = "synthetic", CuttingMachineName = null, BendingMachineName = null
        };
    }
}
