// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.IO;
using System.Linq;

/// <summary>Disposable stand-in for the public Windows setup and menu contracts.</summary>
public static class SmokeAddon
{
    public static int Main(string[] args)
    {
        string data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Showcellar", "Server");
        Directory.CreateDirectory(data);
        bool setup = Path.GetFileName(Environment.GetCommandLineArgs()[0])
            .Equals("setup.exe", StringComparison.OrdinalIgnoreCase);
        string receipt = Path.Combine(data, setup ? "smoke-setup.tsv" : "smoke-menu.tsv");
        int status = 0;
        if (setup && args.Length == 7 && args[0] == "before")
        {
            int runs = File.Exists(receipt)
                ? File.ReadLines(receipt).Count(previous => previous.StartsWith("before\t", StringComparison.Ordinal))
                : 0;
            status = runs == 0 ? 3 : runs == 1 ? 23 : 0;
        }

        string line = (args.Length == 0 ? "<no arguments>" : string.Join("\t", args))
            + "\t" + status + "\t" + Environment.GetEnvironmentVariable("SLOPTANK_EXIT_WITH_PARENT")
            + Environment.NewLine;
        File.AppendAllText(receipt, line);
        Console.WriteLine("Public smoke fixture returned {0}.", status);
        return status;
    }
}
