using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.Integration.Common.FileWatcher;

namespace QF.BySoft.Integration.Features.AgentOutputFile;

/// <summary>
///     Service that watches on the output directory of the agent for *.json files
///     Calls AgentOutputFileCreatedHandler if a file is created
/// </summary>
public class AgentOutputFileWatcherService : FileWatcherService
{
    private readonly ILogger<AgentOutputFileWatcherService> _logger;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly AgentReplyOutbox _outbox;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    // The host waits 30 seconds. A started check gets most of that time, then it is cancelled and done again after the start
    private static readonly TimeSpan s_stopGrace = TimeSpan.FromSeconds(20);
    private readonly ConcurrentDictionary<Task, byte> _running = new();
    private readonly ConcurrentDictionary<string, bool> _files = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _aborting = new();
    private Task _delivery = Task.CompletedTask;

    public AgentOutputFileWatcherService(
        IServiceScopeFactory serviceScopeFactory,
        IOptions<BySoftIntegrationSettings> options,
        AgentReplyOutbox outbox,
        ILogger<AgentOutputFileWatcherService> logger)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _logger = logger;
        _outbox = outbox;

        // add file watcher to the agent output directory
        var bySoftIntegrationSettings = options.Value;
        var directory = bySoftIntegrationSettings.GetOrCreateAgentOutputDirectory(Constants.IntegrationName, true);
        if (bySoftIntegrationSettings.NumberOfConcurrentTasks > 1)
        {
            _semaphore = new(bySoftIntegrationSettings.NumberOfConcurrentTasks, bySoftIntegrationSettings.NumberOfConcurrentTasks);
            _logger.LogInformation("Semaphore initialized with {NumberOfConcurrentTasks} concurrent tasks", bySoftIntegrationSettings.NumberOfConcurrentTasks);
        }
        AddFileWatcher(directory, "*.json");
        _logger.LogInformation("File watch added on: '{Directory}' with filter: *.json", directory);
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _outbox.RemoveIncompleteFiles();
        _delivery = DeliverUntilStoppedAsync();
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _stopping.CancelAsync();
        _aborting.CancelAfter(s_stopGrace);
        await using (cancellationToken.Register(_aborting.Cancel))
        {
            await Task.WhenAll(_running.Keys.Append(_delivery));
        }
    }

    protected override void OnAllChanges(object sender, FileSystemEventArgs e)
    {
        if (e.ChangeType == WatcherChangeTypes.Created)
        {
            Track(HandleFileAsync(e.FullPath));
        }
    }

    protected override void OnExistingFile(object sender, FileSystemEventArgs e)
    {
        Track(HandleFileAsync(e.FullPath));
    }

    private void Track(Task task)
    {
        _running.TryAdd(task, 0);
        _ = task.ContinueWith(x => _running.TryRemove(x, out _), TaskScheduler.Default);
    }

    private async Task HandleFileAsync(string filePath)
    {
        // Reported again while it is handled: looked at once more afterwards, because it can be a new request with the same name
        if (_files.AddOrUpdate(filePath, false, (_, _) => true))
        {
            return;
        }

        do
        {
            _files[filePath] = false;
            await HandleFileOnceAsync(filePath);
        } while (!_files.TryRemove(new(filePath, false)));
    }

    private async Task HandleFileOnceAsync(string filePath)
    {
        try
        {
            await _semaphore.WaitAsync(_stopping.Token);
        }
        catch (OperationCanceledException)
        {
            // Not started: the file stays in Output for the next start
            return;
        }

        try
        {
            await HandleCreatedFileAsync(filePath, _aborting.Token);
        }
        catch (OperationCanceledException) when (_aborting.IsCancellationRequested)
        {
            _logger.LogWarning("Stopped before the answer, done again after the start: {FilePath}", filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while processing file {FilePath}", filePath);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task DeliverUntilStoppedAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                _outbox.Deliver();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Replies could not be delivered, trying again");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), _stopping.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private async Task HandleCreatedFileAsync(string filePath, CancellationToken cancellationToken)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<AgentOutputFileCreatedHandler>();
        await handler.HandleAsync(new AgentOutputFileCreated(filePath), cancellationToken);
    }
}
