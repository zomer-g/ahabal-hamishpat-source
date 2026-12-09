namespace Ahabal.Core.Errors;

/// <summary>
/// A response the server rejected. <see cref="MessageId"/> is the raw code from
/// //ResponseHeader/MessageId; <see cref="MessageDesc"/> is the server's own Hebrew text
/// and is safe to show a user verbatim.
/// </summary>
public class NetHamishpatException : Exception
{
    public NetHamishpatException(string messageId, string? messageDesc, string userMessage)
        : base(userMessage)
    {
        MessageId = messageId;
        MessageDesc = messageDesc;
    }

    public string MessageId { get; }
    public string? MessageDesc { get; }
}

/// <summary>1848 — a required field was missing or malformed. Always our bug.</summary>
public sealed class MissingRequiredFieldException(string id, string? desc)
    : NetHamishpatException(id, desc, "שדה חובה חסר בבקשה. זו תקלה בתוכנה.");

/// <summary>1849 — a field value the server would not accept. Usually user input.</summary>
public sealed class InvalidFieldValueException(string id, string? desc)
    : NetHamishpatException(id, desc, "אחד מפרטי הבקשה אינו תקין.");

/// <summary>2594 — UserType arrived corrupted, i.e. the request was not sent as UTF-8 bytes.</summary>
public sealed class EncodingRejectedException(string id, string? desc)
    : NetHamishpatException(id, desc, "בעיית קידוד בשליחת הבקשה. זו תקלה בתוכנה.");

/// <summary>
/// 2627 — the four second-generation services reject every payload we know how to build.
/// This is the error that gates hearings, pleas, submissions and code tables.
/// </summary>
public sealed class PayloadRejectedException(string id, string? desc)
    : NetHamishpatException(id, desc,
        "השירות הזה אינו זמין דרך הממשק כרגע. ראו הסבר במסך היכולות החסומות.");

/// <summary>2681 — an internal "Bridge" service failed. Often transient, and often
/// caused by asking for attachments; the caller may retry with GetAttachments=false.</summary>
public sealed class BridgeErrorException(string id, string? desc)
    : NetHamishpatException(id, desc, "שירות פנימי בנט המשפט לא הגיב. אפשר לנסות שוב.");

/// <summary>5533 — the request root element name was wrong. Always our bug.</summary>
public sealed class UnknownRequestRootException(string id, string? desc)
    : NetHamishpatException(id, desc, "מבנה הבקשה שגוי. זו תקלה בתוכנה.");

/// <summary>
/// The certificate authenticated fine, but this lawyer has no access to this case.
/// A normal outcome — a mistyped number, or a case someone else handles — so it gets its
/// own type rather than surfacing as a generic failure the user reads as a bug.
/// </summary>
public sealed class CaseNotPermittedException(string id, string? desc)
    : NetHamishpatException(id, desc,
        "אין לכם הרשאה לתיק הזה. ודאו את מספר התיק, ושאתם רשומים כמייצגים בו.");

/// <summary>The smart card is missing, locked, or the TLS handshake could not use it.</summary>
public sealed class CardUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Something only ממשק בתי תוכנה can give was asked of an installation that has no card.
/// </summary>
/// <remarks>
/// Not a card problem, and deliberately not <see cref="CardUnavailableException"/>: that one
/// tells the lawyer to insert a card, and this installation chose to work without one. The
/// screens say the item is not available in this mode, rather than that something is broken.
/// </remarks>
public sealed class ApiNotInModeException()
    : Exception(
        "ממשק בתי תוכנה אינו זמין כשהתוכנה עובדת בהזדהות לאומית, בלי כרטיס. " +
        "המידע בתיק נאסף מאתר נט המשפט בלבד.");

/// <summary>
/// ממשק בתי תוכנה answered with something that is not a SOAP response at all.
/// </summary>
/// <remarks>
/// Seen on 21.10, at night, while the portal was failing too: the body was not XML, and the
/// parser's own sentence — "'1' is an unexpected token. The expected token is '"' or '''" —
/// went straight to the screen. Almost always a maintenance or error page served in place of
/// the service. Not a <see cref="NetHamishpatException"/>: that is the service refusing, and
/// this is the service not being there.
/// </remarks>
public sealed class ApiNotAnsweringException(string? pageTitle, Exception inner)
    : Exception(
        "ממשק בתי תוכנה החזיר דף שאינו תשובה של השירות" +
        (string.IsNullOrWhiteSpace(pageTitle) ? "" : $" (\"{pageTitle}\")") +
        ". לרוב זה אומר שהשירות בתחזוקה או אינו זמין כרגע.",
        inner)
{
    /// <summary>The title of the page that came back, when it had one.</summary>
    public string? PageTitle { get; } = pageTitle;
}
