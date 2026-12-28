using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;

namespace QF.BySoft.Integration.Features.AgentOutputFile;

/// <summary>
///     Keeps each reply on disk until the agent has room for it in Input, and each answered request until it is archived.
///     A request is answered once: its marker survives a failed archive and a restart.
/// </summary>
/// <remarks>
///     The folder is beside Input and not inside it: the agent reacts to files that appear in Input and not to a rename inside it.
///     A move on the same volume makes the whole file appear at once.
/// </remarks>
public class AgentReplyOutbox(IOptions<BySoftIntegrationSettings> options, ILogger<AgentReplyOutbox> logger)
{
    private const string ReplyExtension = ".reply";
    private const string AnsweredExtension = ".answered";
    private const string Processed = "Processed";
    private const string Error = "Error";
    private readonly BySoftIntegrationSettings _settings = options.Value;
    private readonly HashSet<string> _reported = [];
    private readonly Lock _lock = new();

    public bool IsAnswered(string requestFilePath)
    {
        return File.Exists(GetMarkerPath(requestFilePath));
    }

    public void Save(string requestFilePath, bool succeeded, Guid? partTypeId, string? reply)
    {
        lock (_lock)
        {
            if (reply != null)
            {
                // The time in front keeps the order of two replies for one part
                WriteComplete(Path.Combine(GetDirectory(), $"{DateTime.UtcNow:yyyyMMddHHmmssfffffff}_{partTypeId}{ReplyExtension}"), reply);
            }

            WriteComplete(GetMarkerPath(requestFilePath), succeeded ? Processed : Error);
        }
    }

    public void Deliver()
    {
        lock (_lock)
        {
            var waiting = new HashSet<string>();
            foreach (var reply in Directory.GetFiles(GetDirectory(), $"*{ReplyExtension}").Order(StringComparer.Ordinal))
            {
                var partTypeId = Path.GetFileNameWithoutExtension(reply).Split('_')[1];
                if (waiting.Contains(partTypeId) || !Try(reply, () => MoveToInput(reply, $"{partTypeId}.json")))
                {
                    waiting.Add(partTypeId);
                }
            }

            foreach (var marker in Directory.GetFiles(GetDirectory(), $"*{AnsweredExtension}"))
            {
                Try(marker, () => Archive(marker));
            }
        }
    }

    public void RemoveIncompleteFiles()
    {
        foreach (var file in Directory.GetFiles(GetDirectory(), "*.tmp"))
        {
            File.Delete(file);
        }
    }

    private bool MoveToInput(string reply, string fileName)
    {
        var target = Path.Combine(_settings.GetInputDirectory(Constants.IntegrationName), fileName);
        if (File.Exists(target))
        {
            // The agent has not read the previous reply for this part yet
            return false;
        }

        File.Move(reply, target, overwrite: false);
        logger.LogInformation("Response send. Response file: {ResponseFileName}", fileName);
        return true;
    }

    private bool Archive(string marker)
    {
        var requestFilePath = Path.Combine(_settings.GetOutputDirectory(Constants.IntegrationName), Path.GetFileNameWithoutExtension(marker));
        if (File.Exists(requestFilePath))
        {
            if (File.ReadAllText(marker) == Processed)
            {
                _settings.MoveFileToProcessed(Constants.IntegrationName, requestFilePath);
            }
            else
            {
                _settings.MoveFileToError(Constants.IntegrationName, requestFilePath);
            }
        }

        File.Delete(marker);
        return true;
    }

    private bool Try(string file, Func<bool> action)
    {
        try
        {
            var done = action();
            _reported.Remove(file);
            return done;
        }
        catch (Exception ex)
        {
            // Tried again every second, reported once
            if (_reported.Add(file))
            {
                logger.LogError(ex, "Not finished yet, trying again: {File}", file);
            }

            return false;
        }
    }

    private string GetMarkerPath(string requestFilePath)
    {
        return Path.Combine(GetDirectory(), Path.GetFileName(requestFilePath) + AnsweredExtension);
    }

    private string GetDirectory()
    {
        return _settings.GetStagingDirectory(Constants.IntegrationName);
    }

    private static void WriteComplete(string path, string content)
    {
        var temporaryFile = $"{path}.tmp";
        File.WriteAllText(temporaryFile, content);
        File.Move(temporaryFile, path, overwrite: true);
    }
}
