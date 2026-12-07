namespace Gust.Update;

/// <summary>
/// The public keys a release may be signed with (base64 SubjectPublicKeyInfo, ECDSA P-256): the everyday one and the spare.
/// The private halves are the owner's alone. Empty until the owner has made them; until then no update is accepted.
/// </summary>
public static class UpdateKeys
{
    public static IReadOnlyList<string> PublicKeys { get; } = [];
}
