using System;
using System.IO;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Glacier.Scrape.App.Services;

namespace Glacier.Scrape.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var appBuilder = PhotinoBlazorAppBuilder.CreateDefault(args);

        appBuilder.Services.AddHttpClient("ScrapeInspector", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        appBuilder.Services.AddSingleton<ScrapeInspectorState>(sp =>
            new ScrapeInspectorState(sp.GetRequiredService<IHttpClientFactory>().CreateClient("ScrapeInspector")));

        appBuilder.RootComponents.Add<App>("#app");

        var app = appBuilder.Build();

        app.MainWindow
            .SetTitle("Glacier Scrape Inspector")
            .SetUseOsDefaultSize(false)
            .SetSize(1420, 900)
            .SetMinSize(1024, 680)
            .Center();

        string iconPath = Path.Combine(baseDir, "wwwroot", OperatingSystem.IsWindows() ? "app.ico" : "app-icon.png");
        if (File.Exists(iconPath))
        {
            app.MainWindow.SetIconFile(iconPath);
        }

        app.Run();
    }
}
