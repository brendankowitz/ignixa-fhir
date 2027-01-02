namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>One bounded reference graph. Every world is loaded into the same database under ids no other world uses.</summary>
internal sealed class World(int number, IReadOnlyList<GraphResource> resources)
{
    /// <summary>Added to a current version's surrogate id to give its superseded version's.</summary>
    public const int SupersededOffset = 8;

    private const int SlotsPerWorld = 16;
    private const long FirstSurrogateId = 1_000_000;

    public int Number { get; } = number;

    public IReadOnlyList<GraphResource> Resources { get; } = resources;

    /// <summary>Orders graphs by size so a violation is reported on the simplest one.</summary>
    public int Weight { get; } = resources.Sum(r => 4 + r.Codes.Count + (2 * r.Edges.Count));

    public static int NumberOf(long surrogateId) => (int)((surrogateId - FirstSurrogateId) / SlotsPerWorld);

    /// <summary>A reference reaches a resource only when it is local, exists and is not deleted.</summary>
    public GraphResource? Follow(Edge edge)
        => edge.External
            ? null
            : Resources.FirstOrDefault(r => !r.Deleted && r.Type == edge.TargetType && r.Id == edge.TargetId);

    /// <summary>
    /// Enumerates the whole bound: two Observations, two Patients, one Practitioner. o1, p1 and r1 share a
    /// ResourceId, as do o2 and p2, so a join that forgets the resource type finds the wrong row.
    /// </summary>
    public static IReadOnlyList<World> EnumerateAll()
    {
        const int CodeSets = 4;
        const int O1Subjects = 6;
        const int O1Performers = 3;
        const int O2States = 5;
        const int P1States = 9;
        const int P2States = 4;
        const int R1States = 4;

        int count = CodeSets * O1Subjects * O1Performers * O2States * P1States * P2States * R1States;
        var worlds = new List<World>(count);
        for (int number = 0; number < count; number++)
        {
            int rest = number;
            int Next(int choices)
            {
                int choice = rest % choices;
                rest /= choices;
                return choice;
            }

            worlds.Add(Create(
                number,
                o1Codes: Next(CodeSets),
                o1Subject: Next(O1Subjects),
                o1Performer: Next(O1Performers),
                o2State: Next(O2States),
                p1State: Next(P1States),
                p2State: Next(P2States),
                r1State: Next(R1States)));
        }

        return worlds;
    }

    public string Describe() => string.Join(
        "\n",
        Resources.Select(r =>
            $"      {r.Type}/{r.Id} (surrogate {r.SurrogateId}){(r.Deleted ? " DELETED" : string.Empty)}" +
            $" codes=[{string.Join(",", r.Codes)}]" +
            string.Concat(r.Edges.Select(e => $" {e.Parameter}->{(e.External ? "http://other.example/fhir/" : string.Empty)}{e.TargetType}/{e.TargetId}"))));

    private static World Create(int number, int o1Codes, int o1Subject, int o1Performer, int o2State, int p1State, int p2State, int r1State)
    {
        string[][] codeSets = [[], ["a"], ["b"], ["a", "b"]];
        long sid = FirstSurrogateId + ((long)number * SlotsPerWorld);
        string id1 = $"w{number}-1";
        string id2 = $"w{number}-2";
        var toPatient1 = new Edge("subject", "Patient", id1);
        var toPatient2 = new Edge("subject", "Patient", id2);
        var toPractitioner = new Edge("general-practitioner", "Practitioner", id1);

        Edge[] subject = o1Subject switch
        {
            0 => [],
            1 => [toPatient1],
            2 => [toPatient2],
            3 => [toPatient1, toPatient2],
            4 => [new Edge("subject", "Patient", $"w{number}-missing")],
            _ => [toPatient1 with { External = true }],
        };
        Edge[] performer = o1Performer switch
        {
            0 => [],
            1 => [new Edge("performer", "Practitioner", id1)],
            _ => [new Edge("performer", "Patient", id1)],
        };

        var resources = new List<GraphResource>(5)
        {
            new(sid + 1, "Observation", id1, Deleted: false, codeSets[o1Codes], [.. subject, .. performer]),
        };

        // 0 is absent; otherwise the low bit of (state - 1) picks the subject and the high bit adds code a.
        if (o2State > 0)
        {
            resources.Add(new(
                sid + 2,
                "Observation",
                id2,
                Deleted: false,
                codeSets[(o2State - 1) / 2],
                [(o2State - 1) % 2 == 0 ? toPatient1 : toPatient2]));
        }

        // 8 is deleted; otherwise the low bit adds a general-practitioner.
        bool p1Deleted = p1State == 8;
        resources.Add(new(
            sid + 3,
            "Patient",
            id1,
            p1Deleted,
            p1Deleted ? [] : codeSets[p1State / 2],
            !p1Deleted && p1State % 2 == 1 ? [toPractitioner] : []));
        resources.Add(new(sid + 4, "Patient", id2, Deleted: false, codeSets[p2State / 2], p2State % 2 == 1 ? [toPractitioner] : []));

        bool r1Deleted = r1State == 3;
        resources.Add(new(sid + 5, "Practitioner", id1, r1Deleted, r1Deleted ? [] : codeSets[r1State], []));

        return new World(number, resources);
    }
}
