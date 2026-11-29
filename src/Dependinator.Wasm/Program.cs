using Dependinator.Core;
using Dependinator.Core.Parsing.Sources.Wasm;
using Dependinator.Core.Rpc;
using Dependinator.Core.Utils;
using Dependinator.Core.Utils.Logging;
using Dependinator.UI;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.CloudSync;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

namespace Dependinator.Wasm;

internal class Program
{
    public static async Task Main(string[] args)
    {
        ConfigLogger.Configure(new HostLoggingSettings(EnableFileLog: false, EnableConsoleLog: true));
        Log.Info($"#### Starting Dependinator WASM {Build.Info} ...");

        ExceptionHandling.HandleUnhandledExceptions(() => Environment.Exit(-1));

        var builder = WebAssemblyHostBuilder.CreateDefault(args);
        builder.RootComponents.Add<App>("#app");
        builder.RootComponents.Add<HeadOutlet>("head::after");
        // A singleton, not the template's scoped one: the singleton ParserService takes the browser
        // source parser, which downloads the demo models with it. A debug build validates service
        // lifetimes at start (the Development environment) and stopped there on its loading ring.
        builder.Services.AddSingleton(_ => new HttpClient
        {
            BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
        });
        builder.Services.AddDependinatorServices<Program>();
        builder.Services.AddDependinatorBrowserSourceParser();
        builder.Services.AddSingleton<IHostFileSystem, BrowserHostFileSystem>();
        builder.Services.AddSingleton<IHostStoragePaths>(new HostStoragePaths());
        builder.Services.AddJsonRpcInterfaces(typeof(Dependinator.Core.RootClass));

        // Cloud sync — registered after AddDependinatorServices so the explicit
        // ICloudSyncService binding overrides Scrutor's assembly-scanned defaults.
        builder
            .Services.AddOptions<CloudSyncClientOptions>()
            .Bind(builder.Configuration.GetSection(CloudSyncClientOptions.SectionName));
        builder.Services.AddScoped<HttpCloudSyncService>();
        builder.Services.AddScoped<ICloudSyncService, HybridCloudSyncService>();

        var app = builder.Build();
        app.Services.UseJsonRpcClasses(typeof(Dependinator.Core.RootClass));
        app.Services.UseJsonRpcClasses(typeof(DependinatorServiceCollectionExtensions)); // The model queries
        app.Services.UseJsonRpc();

        await app.RunAsync();
    }
}
