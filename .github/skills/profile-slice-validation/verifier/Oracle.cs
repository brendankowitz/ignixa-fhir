namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>
/// The R4 slicing rules, on small records. Uses no JSON, FHIRPath or Ignixa code. An answer is the sorted list of broken
/// rules; an empty one means that the slicing is met.
/// </summary>
internal static class Oracle
{
    public static List<string> Broken(Slicing slicing, IReadOnlyList<Contact> contacts)
        => Broken(slicing, [.. contacts.Select(contact => SliceOf(slicing, contact))]);

    /// <summary>The broken rules when item i is in slice <c>members[i]</c>, or in none if that is null.</summary>
    public static List<string> Broken(Slicing slicing, IReadOnlyList<int?> members)
    {
        var broken = new List<string>();
        for (var s = 0; s < slicing.Slices.Count; s++)
        {
            var slice = slicing.Slices[s];
            var count = members.Count(member => member == s);
            if (count < slice.Min)
            {
                broken.Add($"too-few {slice.Name}");
            }

            if (count > slice.Max)
            {
                broken.Add($"too-many {slice.Name}");
            }
        }

        for (var i = 0; i < members.Count; i++)
        {
            var isLast = members.Skip(i + 1).All(later => later is null);
            if (members[i] is null && (slicing.Rules == "closed" || (slicing.Rules == "openAtEnd" && !isLast)))
            {
                broken.Add($"not-allowed telecom[{i}]");
            }
        }

        // An item in no slice has no place in the order.
        var sliced = members.OfType<int>().ToList();
        if (slicing.Ordered && !sliced.SequenceEqual(sliced.Order()))
        {
            broken.Add("out-of-order");
        }

        broken.Sort(StringComparer.Ordinal);
        return broken;
    }

    /// <summary>The slice whose every discriminator fits. The bound has no slicing where two can fit.</summary>
    private static int? SliceOf(Slicing slicing, Contact contact)
    {
        int? found = null;
        for (var s = 0; s < slicing.Slices.Count; s++)
        {
            var slice = slicing.Slices[s];
            if ((slice.System is null || slice.System == contact.System)
                && (slice.HasPeriod is null || slice.HasPeriod == contact.HasPeriod))
            {
                found = found is null ? s : throw new InvalidOperationException("The slices overlap.");
            }
        }

        return found;
    }
}
