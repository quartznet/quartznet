using System.Text;

namespace Quartz;

/// <summary>
/// A trigger, calendar or job data map that could not be written to, or read back out of, the
/// store's JSON.
/// </summary>
/// <remarks>
/// The cause carries what the serializer objected to — most often that no serializer is registered
/// for a trigger or calendar type of the application's own.
/// </remarks>
public sealed class JsonSerializationException : SchedulerException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JsonSerializationException" /> class.
    /// </summary>
    /// <param name="message">What went wrong.</param>
    public JsonSerializationException(string message) : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JsonSerializationException" /> class.
    /// </summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public JsonSerializationException(string message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>
    /// Whether <see cref="Exception.Message" /> quotes stored JSON, which can hold secrets.
    /// </summary>
    internal bool QuotesStoredJson { get; private init; }

    /// <summary>
    /// Stored JSON that could not be read. The message quotes it whole, because it is the diagnostic of a corrupt
    /// value: whoever passes the message on uses <see cref="MessageForCaller" />.
    /// </summary>
    /// <param name="stored">The JSON as the store holds it, in UTF-8.</param>
    /// <param name="cause">What the serializer objected to.</param>
    internal static JsonSerializationException Unreadable(byte[] stored, Exception cause)
    {
        return new JsonSerializationException($"Could not deserialize JSON: {Encoding.UTF8.GetString(stored)}", cause)
        {
            QuotesStoredJson = true
        };
    }

    /// <summary>
    /// The message of <paramref name="failure" /> without any stored JSON it quotes: what a failed operation tells
    /// its caller, who may see that a value is unreadable without being allowed to see the value.
    /// </summary>
    /// <param name="failure">What went wrong.</param>
    internal static string MessageForCaller(Exception failure)
    {
        return failure is JsonSerializationException { QuotesStoredJson: true }
            ? "the stored JSON could not be deserialized, and the inner exception quotes it"
            : failure.Message;
    }
}