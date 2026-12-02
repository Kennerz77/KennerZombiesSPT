using System.Reflection;
using HarmonyLib;
using Microsoft.AspNetCore.Http;
using SPTarkov.Reflection.Patching;

namespace KennerZombiesServer;

/// <summary>
/// The zombies party checks in every 1-10 s (POST /kzm/party: lobby, invites, the players list), and SPT writes a
/// "[Client Request] /kzm/party" line to its console and log for each one (http.json logRequests, on by default):
/// 22,423 of them in one day's server log, most of the file. Only that one line is skipped, for that one route: every
/// other request is still logged, and a failed /kzm/party request (an error, a 404) is still logged by SPT as before.
/// No setting is changed: this patches SPT's own logging method (found by name, so a renamed SPT just logs as before).
/// </summary>
internal sealed class ZombiesQuietPartyLogPatch : AbstractPatch
{
    // The routes the zombies menus call on a timer: the party check-in, and the Dr. K points balance (every 30 s on the
    // zombies main menu: 2,880 lines a day, found in the 2026-12-02 release log check)
    private static readonly string[] QuietRoutes = { "/kzm/party", "/kzm/points" };

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("SPTarkov.Server.Middleware.SptLoggerMiddleware"), "LogRequest");

    [PatchPrefix]
    private static bool Prefix(HttpContext context)
    {
        string? path = context?.Request?.Path.Value;
        foreach (string route in QuietRoutes)
            if (string.Equals(path, route, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }
}
