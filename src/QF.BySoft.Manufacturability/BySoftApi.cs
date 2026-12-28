using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Manufacturability.Helpers;
using QF.BySoft.Manufacturability.Interfaces;
using QF.BySoft.Manufacturability.Models;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     The BySoft CAM API v1. Parameters go in the address, also beside a json body: the API reads them only there
/// </summary>
public class BySoftApi(HttpClient httpClient, IOptions<BySoftIntegrationSettings> bySoftIntegrationSettings) : IBySoftApi
{
    private static readonly JsonSerializerOptions s_ignoreNullsJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly BySoftIntegrationSettings _settings = bySoftIntegrationSettings.Value;

    public async Task<PartInfo> GetPartInfoAsync(string partUri, CancellationToken cancellationToken)
    {
        return await GetAsync<PartInfo>("Info", $"uri={partUri.UrlEncode()}", cancellationToken);
    }

    public async Task ImportPartAsync(string path, string subDirectory, CancellationToken cancellationToken)
    {
        await SendAsync(HttpMethod.Post, "ImportPart", $"path={path.UrlEncode()}&subdirectory={subDirectory.UrlEncode()}", null, cancellationToken);
    }

    public async Task<string?> GetUriFromPartNameAsync(string partName, string subDirectory, bool includeSubfolders, CancellationToken cancellationToken)
    {
        // Gives the parts with this name in all folders, such as "box://Parts/API/mh-test/project-x#98a5641f-efa2-44b1-a51f-11dbbdb440d8"
        var boxUris = await GetAsync<List<string>>("GetPartUris", $"name={partName.EscapeUriString()}", cancellationToken);

        // ImportPart stores its subdirectory under Parts/API. The box uri uses / where Path.Combine gives \.
        var folder = $"box://Parts/API/{subDirectory.Replace('\\', '/')}".TrimEnd('/');
        var matches = boxUris
            .Where(boxUri => GetFolder(boxUri).Equals(folder, StringComparison.OrdinalIgnoreCase)
                             || (includeSubfolders && GetFolder(boxUri).StartsWith($"{folder}/", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matches.Count > 1)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.PartNotUnique, partName, matches.Count.ToString(), string.Join(", ", matches));
        }

        return matches.SingleOrDefault();
    }

    public async Task UpdatePartAsync(string partUri, UpdatePartArgs updatePartArgs, CancellationToken cancellationToken)
    {
        await SendAsync(HttpMethod.Post, "Update", $"uri={partUri.UrlEncode()}", JsonContent.Create(updatePartArgs, options: s_ignoreNullsJsonOptions), cancellationToken);
    }

    public async Task<SetTechnologyResponse?> SetBendingTechnologyAsync(string partUri, CancellationToken cancellationToken)
    {
        const string call = "SetBendingTechnology";
        var body = await SendAsync(HttpMethod.Post, call, $"uri={partUri.UrlEncode()}&calculateDeduction=true&calculateBendingTime=false", null, cancellationToken);
        return Read<SetTechnologyResponse>(call, body);
    }

    public async Task<SetTechnologyResponse?> SetCuttingTechnologyAsync(string partUri, CancellationToken cancellationToken)
    {
        const string call = "SetCuttingTechnology";
        var info = new CuttingTechnologyInfo { CalculateCuttingTime = true, NoCuttingTechnologyOnOuterContour = false };
        var body = await SendAsync(HttpMethod.Post, call, $"uri={partUri.UrlEncode()}", JsonContent.Create(info), cancellationToken);
        return Read<SetTechnologyResponse>(call, body);
    }

    public async Task<CheckPartResponse> CheckPartAsync(string partUri, CancellationToken cancellationToken)
    {
        return await GetAsync<CheckPartResponse>("CheckPart", $"uri={partUri.UrlEncode()}", cancellationToken);
    }

    public async Task DeletePartAsync(string partUri, CancellationToken cancellationToken)
    {
        await SendAsync(HttpMethod.Post, "Delete", $"uri={partUri.UrlEncode()}", null, cancellationToken);
    }

    private static string GetFolder(string boxUri)
    {
        var path = boxUri.Split('#')[0];
        // Not UrlDecode: a + in a box uri is a literal plus
        return Uri.UnescapeDataString(path[..path.LastIndexOf('/')]);
    }

    private async Task<T> GetAsync<T>(string call, string query, CancellationToken cancellationToken) where T : class
    {
        var body = await SendAsync(HttpMethod.Get, call, query, null, cancellationToken);
        return Read<T>(call, body) ?? throw new ManufacturabilityException(ManufacturabilityProblem.BySoftCallFailed, call, "empty answer");
    }

    private async Task<string> SendAsync(HttpMethod method, string call, string query, HttpContent? content, CancellationToken cancellationToken)
    {
        // Example: http://localhost:56111/api/v1/Parts/Info?uri=box%3A%2F%2FParts%2FPMC%2F1234%2319f4dcd3-cf9e-4698-bc3f-9e34ec603910
        using var request = new HttpRequestMessage(method, $"{_settings.BySoftApiServer}:{_settings.BySoftApiPort}/{_settings.BySoftApiRootPath}/Parts/{call}?{query}");
        request.Content = content;
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return response.IsSuccessStatusCode
                ? body
                : throw CreateFailure(call, response.StatusCode, GetReason(body));
        }
        catch (HttpRequestException exception)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.BySoftNotReachable, exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.BySoftTimeout, exception, call);
        }
    }

    /// <summary>
    ///     A gateway in front of BySoft answers for it with 502, 503 or 504
    /// </summary>
    private static ManufacturabilityException CreateFailure(string call, HttpStatusCode status, string reason)
    {
        var problem = status switch
        {
            HttpStatusCode.GatewayTimeout => ManufacturabilityProblem.BySoftTimeout,
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable => ManufacturabilityProblem.BySoftNotReachable,
            _ => ManufacturabilityProblem.BySoftCallFailed
        };
        return new ManufacturabilityException(problem, call, $"HTTP {(int)status} {reason}");
    }

    private static T? Read<T>(string call, string body) where T : class
    {
        try
        {
            return string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException exception)
        {
            throw new ManufacturabilityException(ManufacturabilityProblem.BySoftCallFailed, exception, call, "unreadable answer");
        }
    }

    /// <summary>
    ///     An error comes as plain text, as a json text or as a json object with the reason in one of its fields
    /// </summary>
    private static string GetReason(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind switch
            {
                JsonValueKind.String => json.RootElement.GetString()!,
                JsonValueKind.Object => new[] { "exceptionMessage", "detail", "message", "title" }
                    .Select(name => json.RootElement.EnumerateObject().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value)
                    .FirstOrDefault(x => x.ValueKind == JsonValueKind.String) is { ValueKind: JsonValueKind.String } reason ? reason.GetString()! : string.Empty,
                _ => string.Empty
            };
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
