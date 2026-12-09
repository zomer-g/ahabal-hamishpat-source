namespace Ahabal.Core.Storage;

/// <summary>
/// The two ways this application can reach נט המשפט.
/// </summary>
/// <remarks>
/// <b>Card</b> is the hybrid that existed first: ממשק בתי תוכנה over the smart card, and the
/// secured portal through the same card. <b>NationalId</b> has no card at all: the lawyer signs in
/// to the portal with הזדהות לאומית, in a window they drive themselves, and everything comes
/// from the portal — decisions without their type, no processes, documents as page images, a
/// slower and less steady sync. The wizard says so before the choice is made.
/// </remarks>
public static class AuthModes
{
    public const string Card = "card";

    public const string NationalId = "nationalId";
}
