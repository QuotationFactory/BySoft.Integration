using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QF.BySoft.Entities;
using QF.BySoft.Entities.Repositories;
using QF.BySoft.Integration.Features.AgentOutputFile;
using QF.BySoft.Integration.Features.BySoftIntegration;
using QF.BySoft.LocalData;
using QF.BySoft.LocalData.Helpers;
using QF.BySoft.Manufacturability;
using QF.BySoft.Manufacturability.Interfaces;

namespace QF.BySoft.Integration.Extensions;

public static class DependencyInjectionExtensions
{
    private static readonly TimeSpan s_downloadTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    ///     Everything between a request and its response, for any transport
    /// </summary>
    public static void AddManufacturabilityCheck(this IServiceCollection services)
    {
        services.AddSingleton(new ExcelWorkbookReader(ApplicationInfo.GetApplicationBasePath()));
        services.AddTransient<IResourceMappingRepository, ResourceMappingRepository>();
        services.AddTransient<IMaterialMappingRepository, MaterialMappingRepository>();
        services.AddTransient<IWorkingStepResourceMappingRepository, WorkingStepResourceMappingRepository>();
        services.AddTransient<IFeaturesMappingRepository, FeaturesMappingRepository>();

        services.AddTransient<RequestPlaceholders>();
        services.AddTransient<PartNamingService>();
        services.AddTransient<PartMappingService>();
        services.AddTransient<ManufacturabilityResponseFactory>();
        services.AddTransient<IBySoftManufacturabilityCheck, BySoftManufacturabilityCheck>();
        services.AddTransient<ManufacturabilityRequestProcessor>();
        services.AddSingleton<InFlightRequests>();

        // The default loggers write whole addresses, and that of a drawing is signed
        services.AddHttpClient<GeometryDownloader>(client => client.Timeout = s_downloadTimeout).RemoveAllLoggers();
        services.AddTransient<BySoftCallLoggingHandler>();
        services.AddHttpClient<IBySoftApi, BySoftApi>((provider, client) =>
                client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<BySoftIntegrationSettings>>().Value.BySoftApiTimeoutSeconds))
            .RemoveAllLoggers()
            .AddHttpMessageHandler<BySoftCallLoggingHandler>();
    }

    public static void AddFileWatchFeature(this IServiceCollection services)
    {
        services.AddTransient<IBySoftIntegration, Features.BySoftIntegration.BySoftIntegration>();
        services.AddTransient<AgentOutputFileCreatedHandler>();
        services.AddSingleton<AgentReplyOutbox>();
        services.AddHostedService<AgentOutputFileWatcherService>();
    }
}
