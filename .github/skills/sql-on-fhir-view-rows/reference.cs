#:project ../SkillHost
using System.Text;
using Ignixa.Skills;

// Checks the oracle, not the product: compares its rows with those of the sql-on-fhir.js reference runner that the
// conformance fixtures come from, on the same views and fewer resources. Runs its src/index.js with stand-ins for FHIRPath
// and schema validation. Needs Node.js and the sql-on-fhir-tests submodule.
// Exit 0: they agree. Exit 1: they differ. Exit 2: something did not run.
return Skill.Main(() =>
{
    Skill.NoArguments(args);
    string index = Path.Combine(Skill.Root, "test", "Ignixa.SqlOnFhir.Tests", "sql-on-fhir-tests", "sof-js", "src", "index.js");
    if (!File.Exists(index))
    {
        throw new NoAnswerException("Run: git submodule update --init test/Ignixa.SqlOnFhir.Tests/sql-on-fhir-tests");
    }

    string work = Path.Combine(Skill.Here, ".scratch", "reference");
    Directories.Reset(work);
    using Teardown cleanup = new(() => Directories.Delete(work));
    string reference = Path.Combine(Skill.Here, "reference");
    foreach (string file in Directory.GetFiles(reference, "*.js").Append(Path.Combine(reference, "compare.mjs")).Append(index))
    {
        File.Copy(file, Path.Combine(work, Path.GetFileName(file)));
    }

    File.WriteAllText(Path.Combine(work, "package.json"), """{"type":"module"}""");
    string program = DotNet.Build(Path.Combine(Skill.Here, "verifier"));
    (int status, string cases) = Proc.Capture("dotnet", [program, "--cases"]);
    if (status != 0)
    {
        throw new NoAnswerException($"The verifier did not list its cases: exit code {status}.");
    }

    int compared = Proc.Run("node", [Path.Combine(work, "compare.mjs")], new() { Input = Encoding.UTF8.GetBytes(cases) });
    return compared == 3 ? 1 : Skill.Answer(compared, 0);
});
