namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>One search: a resource type and the criteria it ANDs together.</summary>
internal sealed record Query(string ResourceType, IReadOnlyList<Criterion> Criteria)
{
    private const int MaxChainDepth = 3;

    public string QueryString => string.Join("&", Criteria.Select(c => $"{c.Key}={c.Value}"));

    public override string ToString() => $"{ResourceType}?{QueryString}";

    /// <summary>Surrogate ids of every resource the query must return.</summary>
    public HashSet<long> Expected(IReadOnlyList<World> worlds)
        => [.. worlds.SelectMany(world => world.Resources
            .Where(r => !r.Deleted && r.Type == ResourceType && Criteria.All(c => c.Holds(world, r)))
            .Select(r => r.SurrogateId))];

    /// <summary>
    /// Every single criterion up to three chain links, every unordered pair up to one link, and every
    /// unordered triple over the core criteria.
    /// </summary>
    public static IReadOnlyList<Query> EnumerateAll()
    {
        string[] types = ["Observation", "Patient", "Practitioner"];
        var queries = new List<Query>();
        foreach (string type in types)
        {
            queries.AddRange(CriteriaFor(type, MaxChainDepth).Select(c => new Query(type, [c])));

            List<Criterion> pairable = CriteriaFor(type, depth: 1);
            queries.AddRange(
                from i in Enumerable.Range(0, pairable.Count)
                from j in Enumerable.Range(i + 1, pairable.Count - i - 1)
                select new Query(type, [pairable[i], pairable[j]]));

            List<Criterion> core = [.. pairable.Where(IsCore)];
            queries.AddRange(
                from i in Enumerable.Range(0, core.Count)
                from j in Enumerable.Range(i + 1, core.Count - i - 1)
                from k in Enumerable.Range(j + 1, core.Count - j - 1)
                select new Query(type, [core[i], core[j], core[k]]));
        }

        return queries;
    }

    private static bool IsCore(Criterion criterion) => criterion switch
    {
        TokenCriterion token => token.Codes.Count == 1,
        ForwardChainCriterion chain => IsCore(chain.Inner),
        ReverseChainCriterion chain => IsCore(chain.Inner),
        _ => false,
    };

    private static List<Criterion> CriteriaFor(string type, int depth)
    {
        string token = type == "Observation" ? "code" : "email";
        var criteria = new List<Criterion>
        {
            new TokenCriterion(token, ["a"], Negated: false),
            new TokenCriterion(token, ["a"], Negated: true),
            new TokenCriterion(token, ["a", "b"], Negated: false),
            new TokenCriterion(token, ["a", "b"], Negated: true),
            new MissingCriterion(token, IsReference: false, Missing: true),
            new MissingCriterion(token, IsReference: false, Missing: false),
        };

        string? reference = type switch
        {
            "Observation" => "subject",
            "Patient" => "general-practitioner",
            _ => null,
        };
        if (reference is not null)
        {
            criteria.Add(new MissingCriterion(reference, IsReference: true, Missing: true));
            criteria.Add(new MissingCriterion(reference, IsReference: true, Missing: false));
        }

        if (depth == 0)
        {
            return criteria;
        }

        List<Criterion> observation = CriteriaFor("Observation", depth - 1);
        List<Criterion> patient = CriteriaFor("Patient", depth - 1);
        List<Criterion> practitioner = CriteriaFor("Practitioner", depth - 1);
        IEnumerable<Criterion> chains = type switch
        {
            "Observation" =>
            [
                .. patient.Select(c => new ForwardChainCriterion("subject", "Patient", c)),
                .. patient.Select(c => new ForwardChainCriterion("performer", "Patient", c)),
                .. practitioner.Select(c => new ForwardChainCriterion("performer", "Practitioner", c)),
            ],
            "Patient" =>
            [
                .. practitioner.Select(c => new ForwardChainCriterion("general-practitioner", "Practitioner", c)),
                .. observation.Select(c => new ReverseChainCriterion("Observation", "subject", c)),
                .. observation.Select(c => new ReverseChainCriterion("Observation", "performer", c)),
            ],
            _ =>
            [
                .. patient.Select(c => new ReverseChainCriterion("Patient", "general-practitioner", c)),
                .. observation.Select(c => new ReverseChainCriterion("Observation", "performer", c)),
            ],
        };

        return [.. criteria, .. chains];
    }
}
