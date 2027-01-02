using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ignixa.Skills;

/// <summary>
/// Runs the TLC model checker in a Java container on the skill's model/&lt;specification&gt;.tla, once per case. The
/// model files go in through standard input, so no directory is shared with the container.
/// </summary>
public static partial class Tlc
{
    // TLC 1.7.4 on eclipse-temurin:21-jre.
    private const string JarUrl = "https://github.com/tlaplus/tlaplus/releases/download/v1.7.4/tla2tools.jar";
    private const string JarSha256 = "936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88";
    private const string JavaImage = "eclipse-temurin@sha256:6685f53f44eb3e4878625c6995e05384066e9d400df2eb18fcc7888740492ec7";

    /// <summary>
    /// With no argument runs every case and compares each result with the one expected; with one case name also prints
    /// TLC's full output, including the counterexample. Exit 0: every case gave its expected result. Exit 1: some case
    /// did not. Exit 2: a tool did not run.
    /// </summary>
    public static int Check(string specification, string heap, IReadOnlyList<string> arguments, IReadOnlyList<ModelCase> cases)
    {
        ModelCase[] selected = arguments switch
        {
            [] => [.. cases],
            [var name] => [.. cases.Where(c => c.Name == name)],
            _ => throw new NoAnswerException("Give one case name, or none for every case."),
        };
        if (selected.Length == 0)
        {
            throw new NoAnswerException($"No case named '{arguments[0]}'.");
        }

        string work = Path.Combine(Skill.Here, ".scratch", "model");
        string jar = Jar(work);
        ContainerEngine engine = ContainerEngine.Find(publishesPorts: false);
        int nameWidth = cases.Max(c => c.Name.Length);
        int invariantWidth = cases.Max(c => c.Invariant.Length);
        int failed = 0;
        foreach (ModelCase modelCase in selected)
        {
            (int status, string output) = RunCase(engine, work, jar, specification, heap, modelCase);
            if (arguments.Count == 1)
            {
                Console.Write(output);
            }

            // TLC exits 0 when it finds no error and 12 when a safety property such as an invariant is violated.
            string result = status == 12 && output.Contains($"Invariant {modelCase.Invariant} is violated", StringComparison.Ordinal) ? "violated"
                : status == 0 && output.Contains("Model checking completed. No error has been found.", StringComparison.Ordinal) ? "holds"
                : "broken";
            if (result == "broken")
            {
                Lines.Print(output.Split('\n').TakeLast(20));
                Console.Error.WriteLine($"TLC exit code {status}.");
                return Skill.NoAnswer;
            }

            string verdict = result == modelCase.Expected ? "ok" : "UNEXPECTED";
            failed = verdict == "ok" ? failed : 1;
            string states = StatesPattern().Matches(output).LastOrDefault()?.Value ?? string.Empty;
            Console.WriteLine(
                $"{verdict,-10} {modelCase.Name.PadRight(nameWidth)} {modelCase.Invariant.PadRight(invariantWidth)} {result,-9} {states}");
        }

        return failed;
    }

    /// <summary>Reads a table with one case per line: name, expected result, invariant, then the columns <paramref name="constants"/> reads.</summary>
    public static IReadOnlyList<ModelCase> Cases(string table, Func<string[], IReadOnlyList<(string Name, string Value)>> constants) =>
    [
        .. table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(fields => new ModelCase(fields[0], fields[1], fields[2], constants(fields[3..]))),
    ];

    /// <summary>Returns <paramref name="defaults"/> with each Name=Value in <paramref name="overrides"/> replacing a default.</summary>
    public static IReadOnlyList<(string Name, string Value)> Constants(
        IEnumerable<(string Name, string Value)> defaults,
        IEnumerable<string> overrides)
    {
        List<(string Name, string Value)> constants = [.. defaults];
        foreach (string constant in overrides)
        {
            string[] parts = constant.Split('=', 2);
            int index = constants.FindIndex(c => c.Name == parts[0]);
            if (parts.Length != 2 || index < 0)
            {
                throw new InvalidOperationException($"'{constant}' does not override a constant.");
            }

            constants[index] = (parts[0], parts[1]);
        }

        return constants;
    }

    private static (int Status, string Output) RunCase(ContainerEngine engine, string work, string jar, string specification, string heap, ModelCase modelCase)
    {
        string directory = Path.Combine(work, modelCase.Name);
        Directories.Reset(directory);
        string model = Path.Combine(directory, specification + ".tla");
        string configuration = Path.Combine(directory, specification + ".cfg");
        File.Copy(Path.Combine(Skill.Here, "model", specification + ".tla"), model);
        IEnumerable<string> lines =
        [
            "SPECIFICATION Spec", $"INVARIANT {modelCase.Invariant}", "CHECK_DEADLOCK FALSE", "CONSTANTS",
            .. modelCase.Constants.Select(c => $"  {c.Name} = {c.Value}"),
        ];
        File.WriteAllText(configuration, string.Join('\n', lines) + "\n");

        using MemoryStream archive = new();
        using (TarWriter tar = new(archive, leaveOpen: true))
        {
            tar.WriteEntry(jar, "tla2tools.jar");
            tar.WriteEntry(model, Path.GetFileName(model));
            tar.WriteEntry(configuration, Path.GetFileName(configuration));
        }

        string log = Path.Combine(directory, "out.log");
        int status;
        using (StreamWriter output = new(log))
        {
            status = engine.Run(
                [
                    "--rm", "-i", "--network", "none", JavaImage, "sh", "-c",
                    $"mkdir -p /tmp/w && cd /tmp/w && tar -xf - && exec java -Xmx{heap} -XX:+UseParallelGC -Djava.io.tmpdir=/tmp/w"
                    + $" -cp tla2tools.jar tlc2.TLC -workers auto -metadir /tmp/w/states {specification}",
                ],
                archive.ToArray(),
                output);
        }

        return (status, File.ReadAllText(log));
    }

    private static string Jar(string work)
    {
        Directory.CreateDirectory(work);
        string jar = Path.Combine(work, "tla2tools.jar");
        if (!File.Exists(jar))
        {
            Download(jar);
        }

        if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(jar))) != JarSha256)
        {
            File.Delete(jar);
            throw new NoAnswerException($"{JarUrl} did not have SHA-256 {JarSha256}.");
        }

        return jar;
    }

    private static void Download(string jar)
    {
        string partial = jar + ".part";
        try
        {
            using HttpClient http = new();
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(JarUrl));
            using HttpResponseMessage response = http.Send(request);
            response.EnsureSuccessStatusCode();
            using (FileStream file = File.Create(partial))
            {
                response.Content.ReadAsStream().CopyTo(file);
            }

            File.Move(partial, jar, overwrite: true);
        }
        catch (HttpRequestException e)
        {
            throw new NoAnswerException($"Could not download {JarUrl}: {e.Message}", e);
        }
    }

    [GeneratedRegex("[0-9,]+ distinct states found")]
    private static partial Regex StatesPattern();
}
