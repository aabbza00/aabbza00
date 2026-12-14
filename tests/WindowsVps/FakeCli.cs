// TEST FIXTURE ONLY: does not connect to cTrader, download ticks, or trade.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

public static class FakeCli
{
    private static string Value(string[] args, string key)
    {
        foreach (string arg in args) if (arg.StartsWith(key + "=", StringComparison.Ordinal)) return arg.Substring(key.Length + 1);
        return null;
    }
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "hang")
        {
            File.WriteAllText(args[1], Process.GetCurrentProcess().Id.ToString());
            Thread.Sleep(20000); return 0;
        }
        if (args.Length == 0 || args[0] != "backtest") return 99;
        string html = Value(args, "--report"), json = Value(args, "--report-json");
        string directory = Path.GetDirectoryName(html);
        File.WriteAllText(Path.Combine(directory, "fixture-arguments.json"), new JavaScriptSerializer().Serialize(args));
        string pwdFile = Value(args, "--pwd-file");
        if (File.ReadAllText(pwdFile) != "fixture-secret") return 98;
        if (directory.Contains("cli-fail")) return 9;
        if (directory.Contains("missing-report")) return 0;
        File.WriteAllText(html, "<html>OFFLINE FIXTURE REPORT ONLY</html>");
        File.WriteAllText(json, directory.Contains("bad-json") ? "{" : "{\"fixture\":true,\"trades\":0}");
        Console.WriteLine(directory.Contains("guard-block") ? "BLOCKED: Live accounts are prohibited" : "OFFLINE FIXTURE: report produced; no market test");
        return 0;
    }
}
