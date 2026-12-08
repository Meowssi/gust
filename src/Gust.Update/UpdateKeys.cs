namespace Gust.Update;

/// <summary>
/// The public keys a release may be signed with (base64 SubjectPublicKeyInfo, ECDSA P-256): the everyday one and the spare.
/// The private halves are the owner's alone. A build trusts only these, so losing both ends updates for good.
/// </summary>
public static class UpdateKeys
{
    public static IReadOnlyList<string> PublicKeys { get; } =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEgOtYL0IhZvYnumqYSqjLedlseEkVrxMNnrO6QoConQ5DFLQGmlXYU/NBtu0izet05nYDSpXSCCz8iZelLJmUrw==", // everyday
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/LQdtE1rd6z4ZHiGkW9Yg+dUt+WHhBBZTtBnl2IKgZkJcCzyt4Y4JVJxTabrTAYZb2pgrgHP1bymDupxxO2tzg==", // spare
    ];
}
