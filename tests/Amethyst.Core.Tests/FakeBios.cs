using System.Text;
using Amethyst.Core.Bios;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tests;

/// <summary>
/// A pretend BIOS in memory, and a pretend SCEWIN in front of it. It does what the real one is known to do: refuses a script with
/// another checksum, ignores protected variables with a warning, and may adjust a setting nobody asked about. No firmware is touched.
/// </summary>
internal sealed class FakeBios : IDisposable
{
    private readonly Func<string, bool, string, string, CancellationToken, Task<ScewinRun>> _runner = Scewin.Runner;
    private readonly Func<bool> _supported = BiosOperations.SupportedFirmware;

    public NvramScript State { get; set; }
    public HashSet<string> Protected { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Calls { get; } = [];
    public int ExitCode { get; set; }
    public string Message { get; set; } = "";
    /// <summary>Runs before a call, with its label: changes the BIOS in between, throws, cancels.</summary>
    public Action<string>? Before { get; set; }
    /// <summary>Changes the text of an export, e.g. to cut it off.</summary>
    public Func<string, string, string>? Garble { get; set; }
    public Action<NvramScript>? AfterImport { get; set; }
    public string? Imported { get; private set; }

    public FakeBios(string export, bool ami = true)
    {
        State = NvramScript.Parse(export);
        Scewin.Runner = Run;
        BiosOperations.SupportedFirmware = () => ami;
    }

    private Task<ScewinRun> Run(string exe, bool import, string path, string label, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add(label);
        Before?.Invoke(label);
        var output = new StringBuilder(Message + "\n");
        var timedOut = false;
        if (!import)
        {
            var text = State.ToText();
            text = Garble?.Invoke(label, text) ?? text;
            if (text == "timeout") timedOut = true;
            else if (text.Length > 0) File.WriteAllText(path, text, Encoding.Latin1);
            return Task.FromResult(new ScewinRun(new ProcessResult(ExitCode, output.ToString(), "", timedOut), "log", text.Length > 0 && !timedOut));
        }
        Imported = File.ReadAllText(path, Encoding.Latin1);
        var script = NvramScript.Parse(Imported);
        if (script.HiiCrc32 != State.HiiCrc32) return Task.FromResult(new ScewinRun(new ProcessResult(1, "ERROR:57 - Script File does not match the target BIOS\nSystem configuration not modified.", "", false), "log", false));
        for (var i = 0; i < script.Settings.Count; i++)
        {
            var (want, have) = (script.Settings[i], State.Settings[i]);
            if (want.CurrentLabel == have.CurrentLabel) continue;
            if (Protected.Contains(have.Name)) { output.AppendLine("WARNING : Cannot update protected variable AmdSetup."); continue; }
            if (want.Kind == NvramKind.Options) State.SetOption(have, want.CurrentCode!); else State.SetNumber(have, want.Value!);
        }
        AfterImport?.Invoke(State);
        return Task.FromResult(new ScewinRun(new ProcessResult(ExitCode, output.ToString(), "", false), "log", false));
    }

    public void Dispose()
    {
        Scewin.Runner = _runner;
        BiosOperations.SupportedFirmware = _supported;
    }

    // ---------- Made-up exports ----------

    public static string Export(string crc, params string[] questions) =>
        $"// Script File Name : nvram.txt\r\n// AMISCE Utility. Ver 5.05.01.0002\r\n// Copyright (c) 2021 AMI. All rights reserved.\r\nHIICrc32= {crc}\r\n\r\n"
        + string.Concat(questions.Select((q, i) => q.Replace("{n}", (i + 1).ToString("X2"))));

    public static string Q(string name, string now, string? def, params string[] options) => $"Setup Question\t= {name}\r\nHelp String\t= Sample\r\nToken\t={{n}}\t// Do NOT change this line\r\nOffset\t={{n}}\r\nWidth\t=01\r\n"
        + (def == null ? "" : $"BIOS Default\t=[{Array.IndexOf(options, def):X2}]{def}\r\n")
        + "Options\t=" + string.Join("\r\n         ", options.Select((o, i) => $"{(o == now ? "*" : "")}[{i:X2}]{o}" + (i == 0 ? "\t// Move \"*\" to the desired Option" : ""))) + "\r\n\r\n";

    public static string N(string name, int value) => $"Setup Question\t= {name}\r\nHelp String\t= Sample\r\nToken\t={{n}}\t// Do NOT change this line\r\nOffset\t={{n}}\r\nWidth\t=02\r\nValue\t=<{value}>\r\n\r\n";
}
