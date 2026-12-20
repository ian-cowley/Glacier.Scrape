namespace Glacier.Scrape.Fuzz;

using System;
using System.IO;
using System.Text;
using Glacier.Scrape.Dom;
using SharpFuzz;

internal static class Program
{
    private static readonly string[] s_targets = ["html"];

    private static int Main(string[] args)
    {
        string? target = Environment.GetEnvironmentVariable("GLACIER_FUZZ_TARGET");
        string? smokeDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--target" && i + 1 < args.Length)
            {
                target = args[++i];
            }
            else if (arg == "--smoke" && i + 1 < args.Length)
            {
                smokeDir = args[++i];
            }
            else
            {
                Console.Error.WriteLine($"Unknown argument: {arg}");
                Console.Error.WriteLine($"Usage: Glacier.Scrape.Fuzz [--target <{string.Join('|', s_targets)}>] [--smoke <seedDir>]");
                return 2;
            }
        }

        target ??= "html";
        if (string.IsNullOrEmpty(target) || Array.IndexOf(s_targets, target) < 0)
        {
            Console.Error.WriteLine($"Missing or unknown fuzz target '{target ?? "<null>"}'. Valid targets: {string.Join(", ", s_targets)}");
            return 2;
        }

        if (smokeDir is not null)
        {
            if (!Directory.Exists(smokeDir))
            {
                Console.Error.WriteLine($"Seed directory not found: {smokeDir}");
                return 2;
            }

            string[] seedFiles = Directory.GetFiles(smokeDir);
            Array.Sort(seedFiles, StringComparer.Ordinal);
            foreach (string seedFile in seedFiles)
            {
                byte[] bytes = File.ReadAllBytes(seedFile);
                RunTarget(target, bytes);
            }

            Console.WriteLine($"Smoke OK: {seedFiles.Length} seeds ({target})");
            return 0;
        }

        Fuzzer.LibFuzzer.Run(span => RunTarget(target, span));
        return 0;
    }

    private static void RunTarget(string target, ReadOnlySpan<byte> data)
    {
        switch (target)
        {
            case "html":
                // HTML parser must never throw on any UTF-8 input.
                _ = CompactHtmlDocument.Parse(Encoding.UTF8.GetString(data));
                break;

            default:
                throw new ArgumentException($"Unsupported fuzz target: {target}", nameof(target));
        }
    }
}
