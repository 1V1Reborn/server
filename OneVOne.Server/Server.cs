using Microsoft.AspNetCore.Connections;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using OneVOne.Photon;

namespace OneVOne;

static class Server
{
    /// <param name="replace">Lets the tests swap the Steam check for their own accounts.</param>
    public static WebApplication Build(string[] args, Action<IServiceCollection>? replace = null)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        // Named, because the tests start this from their own program and the pages are looked up by name.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ApplicationName = typeof(Server).Assembly.GetName().Name });
        var listen = IPAddress.Parse(builder.Configuration["Listen"] ?? "127.0.0.1");
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(listen, GameApi.Port);
            foreach (var port in new[] { PhotonServer.NamePort, PhotonServer.MasterPort, PhotonServer.GamePort, PhotonServer.ChatPort })
                kestrel.Listen(listen, port, socket => socket.UseConnectionHandler<PhotonHandler>());
        });
        builder.Services.AddSingleton<Players>().AddSingleton<GameConfig>().AddSingleton<Seasons>().AddSingleton<Economy>().AddSingleton<PhotonServer>();
        builder.Services.AddRazorPages();
        replace?.Invoke(builder.Services);
        builder.Services.AddHostedService(services => new PingResponder(listen, services.GetRequiredService<ILogger<PingResponder>>()));

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // Every call carries the client version in front, like /v4720_player/login or /v4630_player/login.
            if (context.Request.Path.Value is { } path)
            {
                context.Items["NoChampions"] = path.StartsWith("/v4630_");
                context.Request.Path = Regex.Replace(path, "^/v[0-9]+_", "/");
            }
            try
            {
                await next();
                if (context.Response is { StatusCode: 404, HasStarted: false })
                {
                    app.Logger.LogWarning("The game called {Method} {Path}, which isn't implemented", context.Request.Method, context.Request.Path);
                    await context.Response.WriteAsJsonAsync(new { error = "Not implemented" });
                }
            }
            catch (ApiError e) when (!context.Response.HasStarted)
            {
                app.Logger.LogInformation("{Path} refused: {Reason}", context.Request.Path, e.Message);
                context.Response.StatusCode = e.Status;
                await context.Response.WriteAsJsonAsync(new { error = e.Message });
            }
        });
        app.UseRouting();
        GameApi.Map(app);
        app.MapRazorPages();
        return app;
    }
}
