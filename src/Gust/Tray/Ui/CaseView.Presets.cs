using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Gust.Core.Cases;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Gust.Tray.Ui;

/// <summary>
/// The case list, in the 3D view and the wizard: the case in use, then one "Presets" line that opens the built-in cases inside the
/// same list, so cases the user does not own stay out of sight. Compiled into the AI build only.
/// </summary>
internal static class CasePicker
{
    /// <summary>One line of the list. An empty <paramref name="Id"/> is the "Pick your case…" line.</summary>
    public sealed record Choice(string Id, string Template, string Label);

    /// <summary>Every built-in case, then the plain shapes.</summary>
    public static IReadOnlyList<Choice> Presets { get; } =
    [
        .. CaseTable.All.Select(c => new Choice(c.Id, c.Template, c.Name)),
        .. CaseTemplates.All.Select(t => new Choice(CaseTemplates.CustomCaseId, t.Id, $"Other: {t.Name.ToLowerInvariant()}")),
    ];

    /// <summary>True when the selection is only coming back from the "Presets" line: the case did not change, so nothing is sent.</summary>
    public static bool IsPutBack(SelectionChangedEventArgs e) => e.RemovedItems is [ComboBoxItem { Tag: null }];

    /// <summary>
    /// Fills the list with <paramref name="current"/> selected. Each case item's <see cref="FrameworkElement.Tag"/> is its
    /// <see cref="Choice"/>; the "Presets" line has none.
    /// </summary>
    public static void Fill(ComboBox combo, Choice current)
    {
        // Picking a preset throws away an AI model, which costs money to build again: the line says so.
        var title = current.Id == CaseTemplates.DesignCaseId ? "Presets (replaces your AI model)" : "Presets";
        var first = new ComboBoxItem { Content = current.Label, Tag = current };
        var more = new ComboBoxItem { Content = $"{title}  ▸" };
        var presets = Presets.Where(p => p != current)
            .Select(p => new ComboBoxItem { Content = p.Label, Tag = p, Padding = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed })
            .ToList();

        void Show(bool open)
        {
            foreach (var p in presets) p.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            more.Content = $"{title}  {(open ? "▾" : "▸")}";
        }

        void Toggle(RoutedEventArgs e)
        {
            e.Handled = true; // opening the presets is not a choice: the list stays open
            Show(presets.Count > 0 && presets[0].Visibility != Visibility.Visible);
        }

        more.PreviewMouseLeftButtonUp += (_, e) => Toggle(e);
        more.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space or Key.Right) Toggle(e); };

        combo.Items.Add(first);
        combo.Items.Add(more);
        foreach (var p in presets) combo.Items.Add(p);
        combo.SelectedItem = first;
        combo.DropDownClosed += (_, _) =>
        {
            Show(false);
            if (combo.SelectedItem == more) combo.SelectedItem = first; // left by the keyboard: it is not a case
        };
        ChooseOnlyFromTheOpenList(combo);
    }

    /// <summary>
    /// A closed list that has the keyboard changes its choice on the mouse wheel, arrows and typed letters, even onto a hidden
    /// line. Here that would replace the case, so a choice is made only in the open list.
    /// </summary>
    private static void ChooseOnlyFromTheOpenList(ComboBox combo)
    {
        combo.IsTextSearchEnabled = false;
        combo.PreviewMouseWheel += (_, e) => { if (!combo.IsDropDownOpen) e.Handled = true; };
        combo.PreviewKeyDown += (_, e) => OnClosedKey(combo, e);
    }

    private static void OnClosedKey(ComboBox combo, KeyEventArgs e)
    {
        if (combo.IsDropDownOpen) return;
        if (e.Key is Key.Up or Key.Down or Key.Space or Key.Enter) combo.IsDropDownOpen = true;
        else if (e.Key is not (Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
        e.Handled = true;
    }
}
