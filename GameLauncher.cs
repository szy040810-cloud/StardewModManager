using System;
using System.Diagnostics;
using System.IO;

static class GameLauncher
{
    public static Process Start(PackStore store, string name)
    {
        string game = store.GameRoot;
        var install = new GameLocatorService(null).Inspect(game);
        if (install.GameMissing.Length != 0 || install.ApiMissing.Length != 0)
            throw new InvalidOperationException("游戏或 SMAPI 不完整：" +
                String.Join(", ", install.GameMissing) + " " + String.Join(", ", install.ApiMissing));

        string exe = Path.Combine(game, "StardewModdingAPI.exe");
        foreach (var running in Process.GetProcessesByName("StardewModdingAPI"))
        {
            using (running)
            {
                if (!running.HasExited)
                    throw new InvalidOperationException("已有 SMAPI 正在运行，请退出后再启动。");
            }
        }
        store.Inspect(name);
        string mods = store.ModsPath(name);
        var info = new ProcessStartInfo {
            FileName = exe,
            WorkingDirectory = game,
            Arguments = "--mods-path \"" + mods + "\"",
            UseShellExecute = true
        };
        var process = Process.Start(info);
        if (process == null) throw new InvalidOperationException("未能启动 SMAPI");
        return process;
    }
}
