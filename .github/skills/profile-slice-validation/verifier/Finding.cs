namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>Recognises a known finding by its exact wrong answer. Any other wrong answer is new.</summary>
internal static class Finding
{
    private const string Lost = "differential-second-slice-loses-its-children";
    private const string Absence = "absence-slice-takes-items-with-the-element";

    public static string? Match(Slicing slicing, Form form, IReadOnlyList<Contact> contacts, List<string> actual)
    {
        var canLose = form == Form.Differential && slicing.Slices.Count == 2 && slicing.OnSystem;
        var canInvert = slicing.Slices.Any(slice => slice.HasPeriod == false);
        bool Gives(bool lost, bool absence) => actual.SequenceEqual(Wrong(slicing, contacts, lost, absence));

        return canLose && Gives(lost: true, absence: false) ? Lost
            : canInvert && Gives(lost: false, absence: true) ? Absence
            : canLose && canInvert && Gives(lost: true, absence: true) ? $"{Lost}+{Absence}"
            : null;
    }

    /// <summary>
    /// The answer of a validator that takes the first slice that fits, and has one or both defects.
    /// <paramref name="lost"/>: the second slice has no fixed system, so nothing fits it; with no other discriminator the
    /// whole slicing is deferred. <paramref name="absence"/>: "the element is absent" is read as "the element is present".
    /// </summary>
    private static List<string> Wrong(Slicing slicing, IReadOnlyList<Contact> contacts, bool lost, bool absence)
    {
        if (lost && !slicing.OnPeriod)
        {
            return ["deferred"];
        }

        bool Fits(Slice slice, int index, Contact contact)
            => !(lost && index == 1)
                && (slice.System is null || slice.System == contact.System)
                && (slice.HasPeriod is null || (absence || slice.HasPeriod.Value) == contact.HasPeriod);

        return Oracle.Broken(slicing, [.. contacts.Select(contact =>
        {
            var fitting = slicing.Slices.Index().Where(each => Fits(each.Item, each.Index, contact)).ToList();
            return fitting.Count == 0 ? (int?)null : fitting[0].Index;
        })]);
    }
}
