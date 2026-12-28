using System;
using System.Collections.Generic;
using System.Linq;
using MetalHeaven.Agent.Shared.External.Messages;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability.Models;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     Decides whether a part is manufacturable and builds the response. No I/O
/// </summary>
public class ManufacturabilityResponseFactory(IOptions<BySoftIntegrationSettings> options)
{
    private readonly ManufacturabilityMessageFormatter _messages = new(options.Value.MessageLanguage);
    private readonly HashSet<string> _warningsAsErrors = options.Value.WarningsAsErrors.ToHashSet(StringComparer.OrdinalIgnoreCase);

    public RequestManufacturabilityCheckOfPartTypeMessageResponse CreateResponse(RequestManufacturabilityCheckOfPartTypeMessage request, string partName, BySoftCheckResult result)
    {
        var logs = GetTechnologyLogs(request, CheckArea.Cutting, result.Cutting)
            .Concat(result.HasBending ? GetTechnologyLogs(request, CheckArea.Bending, result.Bending) : [])
            .Concat(GetDetailLogs(request, CheckArea.Geometry, result.Check.GeometryDetails))
            .Concat(GetDetailLogs(request, CheckArea.Cutting, result.Check.CuttingDetails))
            .Concat(GetDetailLogs(request, CheckArea.Bending, result.Check.BendingDetails))
            .ToList();

        // Only a known positive state passes
        var state = result.Check.State?.ToLowerInvariant();
        if (state is not ("ok" or "warningfound" or "errorfound"))
        {
            logs.Add(CreateLog(request, EventLogLevel.Error, _messages.UnknownState(result.Check.State)));
        }
        else if (state == "errorfound" && logs.All(x => x.Level != EventLogLevel.Error))
        {
            logs.Add(CreateLog(request, EventLogLevel.Error, _messages.RefusedWithoutReason()));
        }

        var isManufacturable = logs.All(x => x.Level != EventLogLevel.Error);
        if (isManufacturable)
        {
            logs.Add(CreateLog(request, EventLogLevel.Information, _messages.Manufacturable(request.PartType.Name, logs.Count > 0)));
        }

        return CreateResponse(request, partName, isManufacturable, logs);
    }

    public RequestManufacturabilityCheckOfPartTypeMessageResponse CreateResponse(RequestManufacturabilityCheckOfPartTypeMessage request, string? partName, ManufacturabilityException problem)
    {
        return CreateResponse(request, partName, false, [CreateLog(request, EventLogLevel.Error, _messages.Problem(problem))]);
    }

    public EventLog CreateFeedback(RequestManufacturabilityCheckOfPartTypeMessage request, Func<ManufacturabilityMessageFormatter, string> message)
    {
        return CreateLog(request, EventLogLevel.Information, message(_messages));
    }

    private IEnumerable<EventLog> GetTechnologyLogs(RequestManufacturabilityCheckOfPartTypeMessage request, CheckArea area, SetTechnologyResponse? technology)
    {
        return technology?.Status?.ToLowerInvariant() switch
        {
            "ok" => [],
            "error" => [CreateLog(request, EventLogLevel.Error, _messages.TechnologyFailed(area, technology.Message))],
            // CheckPart still gives the verdict
            _ => [CreateLog(request, EventLogLevel.Warning, _messages.TechnologyWarning(area, technology?.Message))]
        };
    }

    private IEnumerable<EventLog> GetDetailLogs(RequestManufacturabilityCheckOfPartTypeMessage request, CheckArea area, CheckPartDetails[]? details)
    {
        // The API declares no list of states and may send null for every field
        return (details ?? [])
            .Select(x => (x.Description, Level: GetLevel(x)))
            .Where(x => x.Level != null)
            .Select(x => CreateLog(request, x.Level!.Value, _messages.Detail(area, x.Description)));
    }

    private EventLogLevel? GetLevel(CheckPartDetails detail)
    {
        if (detail.Description != null && _warningsAsErrors.Contains(detail.Description))
        {
            return EventLogLevel.Error;
        }

        return detail.State?.ToLowerInvariant() switch
        {
            "ok" => null,
            "errorfound" => EventLogLevel.Error,
            "warningfound" => EventLogLevel.Warning,
            _ => EventLogLevel.Information
        };
    }

    private static RequestManufacturabilityCheckOfPartTypeMessageResponse CreateResponse(RequestManufacturabilityCheckOfPartTypeMessage request, string? partName, bool isManufacturable,
        List<EventLog> logs)
    {
        return new RequestManufacturabilityCheckOfPartTypeMessageResponse
        {
            ProjectId = request.ProjectId,
            PartTypeId = request.PartType.Id,
            ExternalKey = partName,
#pragma warning disable CS0612 // Obsolete without a successor in this version of the package
            WorkingStepKey = request.WorkingStepKey,
#pragma warning restore CS0612
            IsManufacturable = isManufacturable,
            EventLogs = logs
        };
    }

    private static EventLog CreateLog(RequestManufacturabilityCheckOfPartTypeMessage request, EventLogLevel level, string message)
    {
        return new EventLog
        {
            DateTime = DateTime.UtcNow,
            Message = message,
            Level = level,
            ProjectId = request.ProjectId,
            PartTypeId = request.PartType.Id
        };
    }
}
