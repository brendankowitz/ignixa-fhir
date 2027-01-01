namespace Ignixa.SearchIncludePagingVerifier;

internal enum ViolationKind
{
    /// <summary>A page lacks an include that is also the first match of the next page.</summary>
    MissingIncludeIsNextMatch,

    /// <summary>A page lacks any other include.</summary>
    MissingInclude,

    /// <summary>A page has an include that no match on it is linked to, or that is itself a match on it.</summary>
    UnexpectedInclude,

    /// <summary>One include is returned more than once for one match page.</summary>
    DuplicateInclude,

    /// <summary>The match pages are not a full, exact split of the graph.</summary>
    WrongMatches,

    /// <summary>An $includes page holds a match, or a page holds more includes than _includesCount.</summary>
    WrongIncludesPage,

    /// <summary>Links did not end within the number of pages any correct answer needs.</summary>
    EndlessLinks,

    /// <summary>The search failed.</summary>
    Failed,
}
