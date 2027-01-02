namespace Ignixa.Skills;

/// <summary>A check could not answer: a build, a tool, a container or a database did not run. The script exits 2.</summary>
public sealed class NoAnswerException : Exception
{
    public NoAnswerException()
    {
    }

    public NoAnswerException(string message)
        : base(message)
    {
    }

    public NoAnswerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
