using System.Windows;
using System.Windows.Controls;
using Gust.Core.Cases;
using Gust.Core.Ipc;
using Gust.Core.Settings;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Gust.Tray.Ui;

/// <summary>The wizard's two 3D steps, "your case" and "place your fans" (spec §11). Compiled into the AI build only.</summary>
internal sealed partial class WizardWindow
{
    private CaseView? _caseView;
    private (string Id, string Template)? _pendingCase;
    private bool _updating;

    partial void SaveShownCase()
    {
        if (_state?.Case is null && _pendingCase is { } pc) _send(s => TrayCommands.Case(s, pc.Id, pc.Template, ""));
    }

    /// <summary>The dashboard owns the AI window (and its log); the wizard is always opened over it.</summary>
    private void BuildWithAi() => (Owner as DashboardWindow)?.OpenAiWindow(_pasted);

    partial void DropCaseView() => _caseView = null;

    partial void UpdateCaseView(State s) => _caseView?.Update(s);

    private UIElement CaseStep()
    {
        var p = new StackPanel();
        p.Children.Add(Note("Pick your case. If it is not listed, pick the nearest shape. You can change it later in the 3D view."));
        var combo = new ComboBox { Style = (Style)FindResource("Picker"), Height = 36, Width = 420, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        var now = _state?.Case;
        // The case on show is the one in use, or the one matched from the parts list; the rest wait behind "Presets".
        var (id, template) = now is not null ? (now.CaseId, now.Template)
            : _match is { Case: { } k } ? (k.Id, k.Template)
            : (CaseTemplates.CustomCaseId, _match?.Template ?? CaseTemplates.Tower);
        var current = now is { CaseId: CaseTemplates.DesignCaseId }
            ? new CasePicker.Choice(now.CaseId, now.Template, "AI model: " + CaseSetupRules.Model(now).Name)
            : CasePicker.Presets.FirstOrDefault(x => x.Id == id && x.Template == template)
                ?? new CasePicker.Choice(id, template, now is null ? "Pick your case…" : CaseSetupRules.Model(now).Name);
        _updating = true;
        CasePicker.Fill(combo, current);
        _updating = false;
        _pendingCase = (current.Id, current.Template);
        CasePicker.Choice? Chosen() => (combo.SelectedItem as ComboBoxItem)?.Tag as CasePicker.Choice;
        combo.SelectionChanged += (_, e) =>
        {
            if (_updating || CasePicker.IsPutBack(e) || Chosen() is not { } it) return;
            if (it.Id == CaseTemplates.DesignCaseId) return; // the model already in use
            _pendingCase = (it.Id, it.Template);
            // Once the list has closed (Gust may ask first). A No redraws the step, with the case still in use.
            Dispatcher.BeginInvoke(() => { if (!_send(s => TrayCommands.Case(s, it.Id, it.Template, ""))) ShowStep(Step); });
        };
        p.Children.Add(combo);
        if (now is null)
        {
            var use = new Button { Content = "Use this case", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
            use.Click += (_, _) => { if (Chosen() is { } it) _send(s => TrayCommands.Case(s, it.Id, it.Template, "")); };
            p.Children.Add(use);
        }
        else p.Children.Add(Note($"Chosen: {CaseSetupRules.Model(now).Name}."));
        return p;
    }

    private UIElement Place()
    {
        var p = new DockPanel();
        var note = Note("Pick a fan in the list, then click its slot in the case, or drag it there. This version cannot light or spin one fan at a time, so place each fan from what you know of your build. You can skip fans.");
        DockPanel.SetDock(note, Dock.Top);
        note.Margin = new Thickness(0, 0, 0, 12);
        p.Children.Add(note);
        _caseView = new CaseView(_send, BuildWithAi);
        p.Children.Add(_caseView);
        return p;
    }
}
