using System;
using System.IO;
using System.Linq;
using System.Reflection;
using MetalHeaven.Agent.Shared.External.Classes;
using MetalHeaven.Agent.Shared.External.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using QF.BySoft.Entities;
using QF.BySoft.Integration.Extensions;
using QF.BySoft.LocalData.Helpers;
using Serilog;

namespace QF.BySoft.Integration;

public static class Program
{
    /// <summary>
    ///     Checks the settings and stops
    /// </summary>
    public const string CheckSettings = "--check-settings";

    public static int Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(Path.Combine(ApplicationInfo.GetApplicationBasePath(), "logs", "log.txt"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        try
        {
            var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            Log.Information("Starting host. Version: {Version}", version);

            using var host = CreateHostBuilder(args).Build();
            // Reading the settings checks them, before any folder is touched
            var settings = host.Services.GetRequiredService<IOptions<BySoftIntegrationSettings>>().Value;
            Log.Information("BySoft settings: {BySoftSettings}", JsonConvert.SerializeObject(settings));

            if (args.Contains(CheckSettings))
            {
                Log.Information("The settings are valid");
                return 0;
            }

            host.Run();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Host terminated unexpectedly");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static IHostBuilder CreateHostBuilder(string[] args)
    {
        return Host.CreateDefaultBuilder(args)
            .UseSerilog()
            .UseWindowsService()
            .UseContentRoot(ApplicationInfo.GetApplicationBasePath())
            .ConfigureServices((hostContext, services) =>
            {
                services.AddOptions<BySoftIntegrationSettings>().Bind(hostContext.Configuration.GetSection("BySoftIntegrationSettings"))
                    .ValidateDataAnnotations();
                services.AddTransient<IAgentMessageSerializationHelper, ExternalAgentMessageSerializationHelper>();
                services.AddManufacturabilityCheck();
                services.AddFileWatchFeature();
            });
    }
}
