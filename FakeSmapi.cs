using System;
using System.IO;

class FakeSmapi
{
    static int Main(string[] args)
    {
        if (args.Length == 0 && Path.GetFileName(Environment.GetCommandLineArgs()[0]) == "Stardew Valley.exe")
        {
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "vanilla.txt"), "ok");
            return 0;
        }
        if (args.Length != 2 || args[0] != "--mods-path" || !Directory.Exists(args[1])) return 2;
        File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "received.txt"),
            new[] { Environment.CurrentDirectory, args[0], args[1] });
        return 0;
    }
}
