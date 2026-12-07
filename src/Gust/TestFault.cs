#if DEBUG
namespace Gust;

/// <summary>The faults a Debug build can be given with <c>-p:GustFault=…</c> (Gust.csproj), to test that an update rolls back.</summary>
internal static class TestFault
{
    public static void Throw(string what) => throw new InvalidOperationException($"Test fault: {what}.");
}
#endif
