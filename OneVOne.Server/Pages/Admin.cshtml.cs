using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace OneVOne.Pages;

/// <summary>There's no password. It only opens in a browser on the PC the server runs on.</summary>
sealed class AdminModel(Players players, Economy economy) : PageModel
{
    public const int MaxMoney = 1_000_000_000;
    [TempData] public string? Done { get; set; }
    [TempData] public string? Problem { get; set; }

    public static bool IsLocal(HttpContext context)
    {
        var host = context.Request.Host.Host.Trim('[', ']');
        return context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address)
            // A website can point its own domain at 127.0.0.1, so the address bar has to say it too.
            && (host == "localhost" || IPAddress.TryParse(host, out var named) && IPAddress.IsLoopback(named))
            // Tunnels and proxies also connect from this PC.
            && !context.Request.Headers.Keys.Any(h => h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) || h.ToLowerInvariant() is "forwarded" or "cf-connecting-ip");
    }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!IsLocal(HttpContext)) context.Result = new ContentResult { StatusCode = 403, Content = $"The admin panel only opens on the PC running the server, at http://127.0.0.1:{GameApi.Port}/admin" };
    }

    public IEnumerable<JsonObject> All => players.All().OrderByDescending(Economy.Trophies);
    public IEnumerable<(string Shelf, int Owned, int Total)> Collection(JsonObject player) => economy.Collection(player);

    public IActionResult OnPostEverything(string id) => Save(id, "now has everything", economy.GiveEverything);

    public IActionResult OnPostName(string id, string? name) => Save(id, "is the new name", player => GameApi.Rename(player, name ?? ""));

    public IActionResult OnPostMoney(string id, int? coins, int? tokens) => Save(id, "has the new balance", player =>
    {
        if (coins is not (>= 0 and <= MaxMoney) || tokens is not (>= 0 and <= MaxMoney)) throw new ApiError(400, $"Coins and tokens are whole numbers from 0 to {MaxMoney:N0}");
        player.Obj("GeneralData")["HardCurrency"] = coins;
        player.Obj("GeneralData")["LoLTokens"] = tokens;
    });

    IActionResult Save(string id, string done, Action<JsonObject> change)
    {
        try
        {
            var name = players.Update(id, player => { change(player); return player.Obj("GeneralData").Str("Nickname"); });
            Done = $"{name} {done}. Restart the game to see it.";
        }
        catch (ApiError e) { Problem = e.Message + ". Nothing was changed."; }
        return RedirectToPage();
    }
}
