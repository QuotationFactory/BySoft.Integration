using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MetalHeaven.Agent.Shared.External.Interfaces;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using QF.BySoft.Entities;
using QF.BySoft.Integration.Features.AgentOutputFile;
using QF.BySoft.Manufacturability;
using QF.Integration.Common.Serialization;
using Versioned.ExternalDataContracts;
using Constants = QF.BySoft.Entities.Constants;

namespace QF.BySoft.Integration.Features.BySoftIntegration;

/// <summary>
///     The exchange by files: reads a request of the agent from Output and leaves the answer for Input
/// </summary>
public class BySoftIntegration(
    ILogger<BySoftIntegration> logger,
    ManufacturabilityRequestProcessor processor,
    IAgentMessageSerializationHelper agentMessageSerializationHelper,
    IOptions<BySoftIntegrationSettings> bySoftIntegrationSettings,
    AgentReplyOutbox outbox) : IBySoftIntegration
{
    // Ten seconds for a file that the agent still writes
    private const int ReadAttempts = 40;
    private static readonly TimeSpan s_readDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan s_duplicateDelay = TimeSpan.FromSeconds(1);

    public async Task HandleManufacturabilityCheckRequestAsync(string jsonFilePath, CancellationToken cancellationToken)
    {
        // A request that was answered may still wait for its archive
        while (File.Exists(jsonFilePath) && !outbox.IsAnswered(jsonFilePath))
        {
            if (await TryAnswerAsync(jsonFilePath, cancellationToken))
            {
                return;
            }

            // An earlier request for the same part is being checked: this one comes after it
            await Task.Delay(s_duplicateDelay, cancellationToken);
        }

        logger.LogInformation("File is already processed: {JsonFilePath}", jsonFilePath);
    }

    private async Task<bool> TryAnswerAsync(string jsonFilePath, CancellationToken cancellationToken)
    {
        if (await ReadRequestAsync(jsonFilePath, cancellationToken) is not var (request, requestId))
        {
            outbox.Save(jsonFilePath, false, null, null);
            outbox.Deliver();
            return true;
        }

        // Asked for inside the check, so that a folder that cannot be used gives an answer too
        var outcome = await processor.ProcessAsync(request, requestId,
            () => bySoftIntegrationSettings.Value.GetStepDownloadDirectory(Constants.IntegrationName), LogFeedbackAsync, cancellationToken);
        if (outcome.Response == null)
        {
            return false;
        }

        // The answer is final from here: a failing delivery or archive is tried again and never changes it
        outbox.Save(jsonFilePath, outcome.Status == ManufacturabilityStatus.Completed, request.PartType.Id, agentMessageSerializationHelper.ToJson(outcome.Response));
        outbox.Deliver();
        return true;
    }

    /// <summary>
    ///     The agent reads one answer per request, so the steps in between only go to the log
    /// </summary>
    private Task LogFeedbackAsync(EventLog feedback, CancellationToken cancellationToken)
    {
        logger.LogInformation("Part {PartTypeId}: {Feedback}", feedback.PartTypeId, feedback.Message);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Reads the request, and tries again while the agent still writes it. Null when it stays unreadable
    /// </summary>
    private async Task<(RequestManufacturabilityCheckOfPartTypeMessage Request, string RequestId)?> ReadRequestAsync(string jsonFilePath, CancellationToken cancellationToken)
    {
        var settings = new JsonSerializerSettings();
        settings.SetJsonSettings();
        settings.AddJsonConverters();
        settings.SerializationBinder = new CrossPlatformTypeBinder();

        for (var attempt = 1;; attempt++)
        {
            try
            {
                var json = await File.ReadAllTextAsync(jsonFilePath, cancellationToken);
                var request = JsonConvert.DeserializeObject<RequestManufacturabilityCheckOfPartTypeMessage>(json, settings)
                              ?? throw new JsonSerializationException("The file is empty.");
                return (request, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..32]);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (attempt == ReadAttempts)
                {
                    // Not the message of the reader: it can quote the signed address in the request
                    logger.LogError("The request cannot be read ({Reason}): {JsonFilePath}", exception.GetType().Name, jsonFilePath);
                    return null;
                }
            }

            await Task.Delay(s_readDelay, cancellationToken);
        }
    }
}
