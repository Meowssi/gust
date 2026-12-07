using System.Text;

namespace Gust.Core.Cases;

/// <summary>
/// The built-in table of popular cases (spec §10): a name maps to a template plus the case's size and slot counts. Only the
/// Lian Li O11 Vision is marked <see cref="CaseModel.Exact"/> (checked against the maker's spec); the rest are close, from
/// memory of the makers' specs, and the user can correct them by picking another template.
/// </summary>
public static class CaseTable
{
    private static CaseModel C(string id, string name, string template, int w, int h, int d, int front, int top, int bottom, int side, int rear,
        bool exact, params string[] aliases) => new(id, name, template, w, h, d, front, top, bottom, side, rear, exact, aliases);

    public static IReadOnlyList<CaseModel> All { get; } =
    [
        // O11 Vision (Lian Li's spec): side 3x120, bottom 3x120, rear 120 or 2x120, no top fans. 482 x 305 x 462 mm (H x W x D).
        C("lian-li-o11-vision", "Lian Li O11 Vision", CaseTemplates.Dual, 305, 482, 462, 0, 0, 3, 3, 2, true, "o11 vision", "o11vision", "o11vx", "o11vp"),
        C("lian-li-o11-dynamic-evo", "Lian Li O11 Dynamic EVO", CaseTemplates.Dual, 285, 465, 459, 0, 3, 3, 3, 1, false, "o11 dynamic evo", "o11d evo"),
        C("lian-li-o11-dynamic-mini", "Lian Li O11 Dynamic Mini", CaseTemplates.Dual, 270, 380, 365, 0, 2, 2, 2, 1, false, "o11 dynamic mini", "o11d mini", "o11 mini"),
        C("lian-li-o11-dynamic", "Lian Li O11 Dynamic", CaseTemplates.Dual, 272, 445, 446, 0, 3, 3, 3, 1, false, "o11 dynamic", "o11d"),
        C("lian-li-lancool-216", "Lian Li Lancool 216", CaseTemplates.Tower, 245, 478, 465, 2, 3, 0, 0, 1, false, "lancool 216", "lancool ii", "lancool 2"),
        C("nzxt-h510-flow", "NZXT H510 Flow", CaseTemplates.Tower, 210, 460, 428, 2, 2, 0, 0, 1, false, "h510 flow", "h510", "h5 flow"),
        C("nzxt-h7-flow", "NZXT H7 Flow", CaseTemplates.Tower, 230, 505, 480, 3, 2, 0, 0, 1, false, "h7 flow", "h7"),
        C("nzxt-h9-flow", "NZXT H9 Flow", CaseTemplates.Dual, 290, 495, 466, 0, 3, 3, 3, 1, false, "h9 flow", "h9"),
        C("fractal-meshify-2", "Fractal Design Meshify 2", CaseTemplates.Tower, 240, 475, 542, 3, 3, 0, 0, 1, false, "meshify 2", "meshify2"),
        C("fractal-north", "Fractal Design North", CaseTemplates.Tower, 215, 447, 469, 3, 3, 0, 0, 1, false, "fractal north", "design north"),
        C("fractal-torrent", "Fractal Design Torrent", CaseTemplates.Tower, 242, 530, 544, 2, 3, 3, 0, 1, false, "torrent"),
        C("fractal-define-7", "Fractal Design Define 7", CaseTemplates.Tower, 240, 475, 547, 3, 3, 0, 0, 1, false, "define 7", "define7"),
        C("corsair-4000d", "Corsair 4000D Airflow", CaseTemplates.Tower, 230, 466, 453, 3, 2, 0, 0, 1, false, "4000d"),
        C("corsair-5000d", "Corsair 5000D Airflow", CaseTemplates.Tower, 245, 520, 520, 3, 3, 0, 0, 1, false, "5000d"),
        C("corsair-7000d", "Corsair 7000D Airflow", CaseTemplates.Tower, 248, 600, 600, 3, 3, 0, 0, 1, false, "7000d"),
        C("corsair-icue-5000x", "Corsair iCUE 5000X RGB", CaseTemplates.Tower, 245, 520, 520, 3, 3, 0, 0, 1, false, "5000x"),
        C("hyte-y60", "HYTE Y60", CaseTemplates.Dual, 285, 465, 440, 0, 3, 3, 3, 1, false, "hyte y60", "y60"),
        C("hyte-y70", "HYTE Y70", CaseTemplates.Dual, 310, 500, 470, 0, 3, 3, 3, 1, false, "hyte y70", "y70"),
        C("phanteks-p400a", "Phanteks Eclipse P400A", CaseTemplates.Tower, 210, 465, 470, 3, 2, 0, 0, 1, false, "p400a", "eclipse p400"),
        C("coolermaster-haf-500", "Cooler Master HAF 500", CaseTemplates.Tower, 230, 500, 470, 2, 3, 0, 0, 1, false, "haf 500", "haf500"),
        C("coolermaster-nr200p", "Cooler Master NR200P", CaseTemplates.SmallForm, 185, 292, 376, 0, 2, 0, 2, 0, false, "nr200p", "nr200"),
        C("ncase-m1", "NCASE M1", CaseTemplates.SmallForm, 160, 240, 330, 0, 2, 0, 2, 0, false, "ncase", "m1 v6"),
    ];

    public static CaseModel? ById(string? id) => All.FirstOrDefault(c => c.Id == id);
}

public sealed record CaseMatch(CaseModel? Case, string Template, bool Exact);

public static class CaseFinder
{
    private static readonly (string Word, string Template)[] Hints =
    [
        ("mini itx", CaseTemplates.SmallForm), ("mini-itx", CaseTemplates.SmallForm), ("itx", CaseTemplates.SmallForm), ("sff", CaseTemplates.SmallForm),
        ("small form", CaseTemplates.SmallForm), ("dual chamber", CaseTemplates.Dual), ("dual-chamber", CaseTemplates.Dual),
        ("o11", CaseTemplates.Dual), ("vertical gpu", CaseTemplates.Dual),
    ];

    /// <summary>
    /// A pasted or typed case name: the table's case when a known alias or name is in it (the longest alias wins, so "O11 Dynamic EVO"
    /// beats "O11 Dynamic"); otherwise the nearest template (keywords like "ITX" or "dual chamber"), or the standard tower.
    /// </summary>
    public static CaseMatch Match(string? name)
    {
        var text = Normalise(name);
        if (text.Length == 0) return new CaseMatch(null, CaseTemplates.Tower, false);
        CaseModel? best = null;
        var bestLen = 0;
        foreach (var c in CaseTable.All)
            foreach (var alias in c.Aliases.Append(c.Name))
            {
                var a = Normalise(alias);
                if (a.Length > bestLen && ContainsWords(text, a)) { best = c; bestLen = a.Length; }
            }
        if (best is not null) return new CaseMatch(best, best.Template, true);
        foreach (var (word, template) in Hints)
            if (ContainsWords(text, Normalise(word))) return new CaseMatch(null, template, false);
        return new CaseMatch(null, CaseTemplates.Tower, false);
    }

    /// <summary>Lowercase, letters and digits only, one space between words.</summary>
    internal static string Normalise(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool ContainsWords(string text, string words) => $" {text} ".Contains($" {words} ", StringComparison.Ordinal);
}
