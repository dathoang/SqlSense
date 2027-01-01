using SqlSense.Data.Connections;
using System;
using System.Linq;
using System.Reflection;
using SqlSense.LanguageServer.Connections;

namespace SqlSense.LanguageServer
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length > 0 && (args[0] == "--version" || args[0] == "-v"))
            {
                Console.WriteLine("sqlsense-ls " + Version);
                return 0;
            }
            if (args.Length > 0 && (args[0] == "connection" || args[0] == "connections"))
            {
                var interactive = !Console.IsInputRedirected;
                return new ConnectionCli(Console.In, Console.Out, ConnectionStore.DefaultPath, interactive).Run(args.Skip(1).ToArray());
            }
            if (args.Length > 0 && args[0] == "run")
            {
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                return new QueryRunner(Console.Out, ConnectionStore.DefaultPath).Run(args.Skip(1).ToArray());
            }
            if (args.Length > 0 && args[0] != "--stdio")
            {
                Console.Error.WriteLine("SqlSense language server. Speaks the Language Server Protocol on stdin/stdout.");
                Console.Error.WriteLine("Usage: sqlsense-ls [--stdio | --version | connection <list|add|test|default|remove|path> | run --file <path>]");
                return args[0] == "--help" || args[0] == "-h" ? 0 : 2;
            }

            // stdout carries the protocol: nothing else may write to it.
            using (var input = Console.OpenStandardInput())
            using (var output = Console.OpenStandardOutput())
            {
                Console.SetOut(Console.Error);
                return new Server(input, output).Run();
            }
        }

        public static string Version =>
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";
    }
}
