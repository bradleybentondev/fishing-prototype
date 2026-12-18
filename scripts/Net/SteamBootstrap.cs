using System;
using System.IO;
using System.Runtime.InteropServices;
using Godot;
using Steamworks;

namespace FishingGame.Net;

/// <summary>Starts and stops the Steam API, and finds steam_api64.dll in the project or next to the game.</summary>
public static class SteamBootstrap
{
    /// <summary>Spacewar, Valve's shared test app. Replace with the real app id once there is one.</summary>
    public const uint DevAppId = 480;

    private static bool _resolverSet;

    public static bool Running { get; private set; }

    public static bool Start(out string message)
    {
        if (Running) { message = "already running"; return true; }
        SetResolver();

        // Lets Steam pick the app without steam_appid.txt in the working directory.
        System.Environment.SetEnvironmentVariable("SteamAppId", DevAppId.ToString());
        System.Environment.SetEnvironmentVariable("SteamGameId", DevAppId.ToString());

        try
        {
            var result = SteamAPI.InitEx(out var error);
            Running = result == ESteamAPIInitResult.k_ESteamAPIInitResult_OK;
            message = Running ? "ok" : $"{result}: {error}";
        }
        catch (DllNotFoundException e)
        {
            message = $"Steam native library not found (steam_api64.dll on Windows). Put it in the project folder; see docs/steam-spike.md. Detail: {e.Message}";
        }
        catch (Exception e)
        {
            message = $"{e.GetType().Name}: {e.Message}";
        }
        return Running;
    }

    public static void Tick()
    {
        if (Running) SteamAPI.RunCallbacks();
    }

    public static void Stop()
    {
        if (!Running) return;
        SteamAPI.Shutdown();
        Running = false;
    }

    private static void SetResolver()
    {
        if (_resolverSet) return;
        _resolverSet = true;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(SteamAPI).Assembly, (name, _, _) =>
            {
                string[] dirs =
                [
                    ProjectSettings.GlobalizePath("res://"),
                    Path.GetDirectoryName(OS.GetExecutablePath()) ?? "",
                ];
                string[] files = [name, name + ".dll", "lib" + name + ".so", "lib" + name + ".dylib"];
                foreach (var dir in dirs)
                    foreach (var file in files)
                        if (NativeLibrary.TryLoad(Path.Combine(dir, file), out var handle)) return handle;
                return IntPtr.Zero; // fall back to the default search
            });
        }
        catch (InvalidOperationException)
        {
            // Already set for this assembly (editor hot reload).
        }
    }
}
