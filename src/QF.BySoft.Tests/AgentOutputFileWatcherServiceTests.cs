using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using QF.BySoft.Entities;
using QF.BySoft.Integration.Features.AgentOutputFile;
using QF.BySoft.Integration.Features.BySoftIntegration;
using QF.BySoft.Tests.Util;
using Xunit;

namespace QF.BySoft.Tests;

public class AgentOutputFileWatcherServiceTests
{
    [Fact]
    public async Task OnAllChangesShouldResolveNewBySoftIntegrationPerCreatedFile()
    {
        var rootDirectory = TestDirectory.Create();

        var state = new TestState(expectedHandledCount: 2);
        var settings = SettingsBuilder.GetBySoftIntegrationSettings();
        settings.RootDirectory = rootDirectory;

        var serviceProvider = BuildServiceProvider(settings, state);
        var sut = new TestAgentOutputFileWatcherService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            serviceProvider.GetRequiredService<IOptions<BySoftIntegrationSettings>>(),
            serviceProvider.GetRequiredService<AgentReplyOutbox>(),
            serviceProvider.GetRequiredService<ILogger<AgentOutputFileWatcherService>>()
        );

        try
        {
            sut.RaiseAllChanges(new FileSystemEventArgs(WatcherChangeTypes.Created, rootDirectory, "first.json"));
            sut.RaiseAllChanges(new FileSystemEventArgs(WatcherChangeTypes.Created, rootDirectory, "second.json"));

            await state.AllHandled.Task.WaitAsync(TimeSpan.FromSeconds(10));

            state.HandledCount.Should().Be(2);
            state.ResolutionCount.Should().Be(2, "a fresh scoped handler dependency graph should be resolved for each event");
        }
        finally
        {
            await sut.StopAsync(CancellationToken.None);
            await serviceProvider.DisposeAsync();
            Directory.Delete(rootDirectory, true);
        }
    }

    [Fact]
    public async Task StopWaitsForTheStartedCheckAndStartsNoOther()
    {
        using var finish = new SemaphoreSlim(0);
        await WithServiceAsync(new TestState(expectedHandledCount: 1) { Work = token => finish.WaitAsync(token) }, async (sut, state) =>
        {
            var stop = sut.StopAsync(CancellationToken.None);

            await Task.Delay(300);
            stop.IsCompleted.Should().BeFalse("a started check is finished first");
            finish.Release();
            await stop.WaitAsync(TimeSpan.FromSeconds(10));
            state.HandledCount.Should().Be(1);
        });
    }

    [Fact]
    public async Task FileThatIsReportedAgainIsLookedAtAfterTheFirstTimeAndNeverAtTheSameTime()
    {
        using var finish = new SemaphoreSlim(0);
        await WithServiceAsync(new TestState(expectedHandledCount: 2) { Work = token => finish.WaitAsync(token) }, async (sut, state) =>
        {
            var other = new FileSystemEventArgs(WatcherChangeTypes.Created, Path.GetTempPath(), "other.json");
            sut.RaiseAllChanges(other);
            SpinWait.SpinUntil(() => state.HandledCount == 3, TimeSpan.FromSeconds(10));
            sut.RaiseAllChanges(other);
            await Task.Delay(300);
            state.HandledCount.Should().Be(3, "the file is still being handled");

            finish.Release(4);
            SpinWait.SpinUntil(() => state.HandledCount == 4, TimeSpan.FromSeconds(10));
            state.HandledCount.Should().Be(4, "it can be a new request with the same name");
            await sut.StopAsync(CancellationToken.None);
        }, concurrentTasks: 4);
    }

    [Fact]
    public async Task StopCancelsTheStartedCheckWhenTheHostGivesNoMoreTime()
    {
        await WithServiceAsync(new TestState(expectedHandledCount: 1) { Work = token => Task.Delay(Timeout.Infinite, token) }, async (sut, _) =>
        {
            using var host = new CancellationTokenSource(200);
            await sut.StopAsync(host.Token).WaitAsync(TimeSpan.FromSeconds(10));
        });
    }

    private static async Task WithServiceAsync(TestState state, Func<TestAgentOutputFileWatcherService, TestState, Task> test, int concurrentTasks = 1)
    {
        var rootDirectory = TestDirectory.Create();
        var settings = SettingsBuilder.GetBySoftIntegrationSettings();
        settings.RootDirectory = rootDirectory;
        settings.NumberOfConcurrentTasks = concurrentTasks;
        await using var serviceProvider = BuildServiceProvider(settings, state);
        var sut = new TestAgentOutputFileWatcherService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            serviceProvider.GetRequiredService<IOptions<BySoftIntegrationSettings>>(),
            serviceProvider.GetRequiredService<AgentReplyOutbox>(),
            serviceProvider.GetRequiredService<ILogger<AgentOutputFileWatcherService>>());
        try
        {
            sut.RaiseAllChanges(new FileSystemEventArgs(WatcherChangeTypes.Created, rootDirectory, "first.json"));
            sut.RaiseAllChanges(new FileSystemEventArgs(WatcherChangeTypes.Created, rootDirectory, "second.json"));
            await state.AllHandled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await test(sut, state);
        }
        finally
        {
            Directory.Delete(rootDirectory, true);
        }
    }

    private static ServiceProvider BuildServiceProvider(BySoftIntegrationSettings settings, TestState state)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<BySoftIntegrationSettings>>(Options.Create(settings));
        services.AddSingleton(Mock.Of<ILogger<AgentOutputFileCreatedHandler>>());
        services.AddSingleton(Mock.Of<ILogger<AgentOutputFileWatcherService>>());
        services.AddSingleton(Mock.Of<ILogger<AgentReplyOutbox>>());
        services.AddSingleton<AgentReplyOutbox>();
        services.AddTransient<IBySoftIntegration>(_ =>
        {
            Interlocked.Increment(ref state.ResolutionCount);
            var bySoftIntegrationMock = new Mock<IBySoftIntegration>();
            bySoftIntegrationMock
                .Setup(x => x.HandleManufacturabilityCheckRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string _, CancellationToken cancellationToken) =>
                {
                    if (Interlocked.Increment(ref state.HandledCount) == state.ExpectedHandledCount)
                    {
                        state.AllHandled.TrySetResult(true);
                    }

                    return state.Work(cancellationToken);
                });
            return bySoftIntegrationMock.Object;
        });
        services.AddTransient<AgentOutputFileCreatedHandler>();

        return services.BuildServiceProvider();
    }

    private sealed class TestAgentOutputFileWatcherService : AgentOutputFileWatcherService
    {
        public TestAgentOutputFileWatcherService(
            IServiceScopeFactory serviceScopeFactory,
            IOptions<BySoftIntegrationSettings> options,
            AgentReplyOutbox outbox,
            ILogger<AgentOutputFileWatcherService> logger)
            : base(serviceScopeFactory, options, outbox, logger)
        {
        }

        public void RaiseAllChanges(FileSystemEventArgs fileSystemEventArgs)
        {
            OnAllChanges(this, fileSystemEventArgs);
        }
    }

    private sealed class TestState(int expectedHandledCount)
    {
        public TaskCompletionSource<bool> AllHandled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ExpectedHandledCount { get; } = expectedHandledCount;
        public Func<CancellationToken, Task> Work { get; init; } = _ => Task.CompletedTask;
        public int HandledCount;
        public int ResolutionCount;
    }
}


