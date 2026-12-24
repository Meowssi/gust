using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Gust.Core.Cases;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Tray;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Gust.Ai;

/// <summary>
/// "Build my case with AI" (AI case spec; AI build only). The one place Gust goes to the network: when the button is pressed, the
/// text in the list box goes to the Claude API with the user's own key, from this unelevated tray. The answer is shown, and nothing
/// changes until "Use this model". The key is never logged, never shown again and never sent to the service.
/// </summary>
internal sealed class AiCaseWindow : Window
{
    private readonly AiKeyStore _keys;
    private readonly Func<Func<State, IReadOnlyList<object>>, bool> _send;
    private readonly FileLog _log;
    private readonly PasswordBox _key = new() { Height = 32, Width = 420, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _keyStatus;
    private readonly Button _forget = new() { Content = "Forget key", Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBox _list = new() { AcceptsReturn = true, Height = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13, TextWrapping = TextWrapping.NoWrap };
    private readonly Button _build = new() { Content = "Build my 3D case" };
    private readonly Button _cancel = new() { Content = "Cancel", Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status;
    private readonly StackPanel _result = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly System.Diagnostics.Stopwatch _elapsed = new();
    private CancellationTokenSource? _running;
    private bool _unused;   // an answer is shown and was not used
    private bool _closeNow;
    private string _given = ""; // the list the setup put in the box

    public AiCaseWindow(AiKeyStore keys, Func<Func<State, IReadOnlyList<object>>, bool> send, Func<string, bool> ask, ResourceDictionary theme, FileLog log, string pasted)
    {
        _keys = keys;
        _send = send;
        _log = log;
        Title = "Build my case with AI";
        Width = 700; Height = 780; MinWidth = 600; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(theme);
        SetResourceReference(BackgroundProperty, "Page");
        UseLayoutRounding = true;
        FontFamily = Gust.Tray.Ui.Palette.Body;

        var p = new StackPanel { Margin = new Thickness(14, 4, 14, 6) };
        p.Children.Add(Words("Claude, an AI made by Anthropic, reads your parts list and describes your PC: case, cooler or radiator, graphics card and every fan position. Gust draws it in 3D.", bright: true));
        p.Children.Add(Words("Sent: the list in the box below (web links removed) and Gust's own fixed instructions. Not sent: anything about your fans, temperatures or PC. Nothing is sent until you press the button."));

        p.Children.Add(Head("Your Claude API key"));
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        keyRow.Children.Add(_key);
        keyRow.Children.Add(_forget);
        p.Children.Add(keyRow);
        p.Children.Add(_keyStatus = Words(""));
        p.Children.Add(Words("Make a key just for this in the Anthropic Console (console.anthropic.com), and delete it there afterwards if you like. Each build is charged to your key: expected to be well under a dollar, not measured. The key is kept only on this PC, encrypted for your Windows account."));

        p.Children.Add(Head("Your parts list"));
        p.Children.Add(Words("On PCPartPicker, copy the list as text and paste it here. A link will not work."));
        _list.Text = pasted;
        _given = _list.Text;
        _list.Margin = new Thickness(0, 8, 0, 0);
        p.Children.Add(_list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_build);
        buttons.Children.Add(_cancel);
        p.Children.Add(buttons);
        p.Children.Add(_status = Words(""));
        p.Children.Add(_result);

        // On a card, so the words read on the glass looks' colourful page too.
        var card = new Border { Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p, Focusable = false }, Margin = new Thickness(12) };
        Content = card;

        foreach (System.Windows.Controls.Control c in new System.Windows.Controls.Control[] { _key, _list })
        {
            c.SetResourceReference(BackgroundProperty, "Raised");
            c.SetResourceReference(ForegroundProperty, "Text");
            c.SetResourceReference(BorderBrushProperty, "Line");
        }
        Loaded += (_, _) =>
        {
            card.Style = (Style)FindResource("PanelBorder");
            _build.Style = (Style)FindResource("Primary");
            _cancel.Style = (Style)FindResource("Ghost");
            _forget.Style = (Style)FindResource("Ghost");
        };
        _build.Click += (_, _) => _ = BuildAsync();
        _cancel.Click += (_, _) => _running?.Cancel();
        _forget.Click += (_, _) =>
        {
            var why = _keys.Forget();
            _key.Clear();
            ShowKeyStatus(why ?? "The key was deleted from this PC.");
        };
        _timer.Tick += (_, _) => _status.Text = $"Asking Claude… {_elapsed.Elapsed.TotalSeconds:0} s. This can take a few minutes.";
        Closing += (_, e) =>
        {
            if (_closeNow || CloseQuestion is not { } question) return;
            e.Cancel = true; // asked once this close is called off: a question inside it would block the whole tray from closing
            Dispatcher.BeginInvoke(() => { if (ask(question)) { _closeNow = true; Close(); } });
        };
        Closed += (_, _) => { _running?.Cancel(); _timer.Stop(); };
        System.Windows.Automation.AutomationProperties.SetName(_key, "Claude API key");
        System.Windows.Automation.AutomationProperties.SetName(_list, "Parts list");
        ShowKeyStatus(null);
    }

    /// <summary>What to ask before this window closes: it would stop a request, or throw an answer away, that the user pays for. Null: nothing to lose.</summary>
    internal string? CloseQuestion =>
        _running is not null ? "Gust is still waiting for Claude's answer. Closing now stops it, and the request may still be charged to your key.\n\nClose anyway?"
        : _unused ? "You have not used the model Claude made. Closing throws it away, and making it again is charged again.\n\nClose anyway?"
        : null;

    /// <summary>The next close goes through without the question (it was answered already, or Gust is quitting).</summary>
    internal void CloseWithoutAsking() => _closeNow = true;

    /// <summary>The setup asked for this window again with a list: it goes in the box, unless the list there was edited here, Claude is reading the list
    /// there or its unused answer is on show: that answer belongs to the list beside it.</summary>
    internal void UseList(string pasted)
    {
        var edited = _list.Text.Trim().Length > 0 && _list.Text != _given;
        if (edited || _running is not null || _unused || pasted.Trim().Length == 0) return;
        _list.Text = pasted;
        _given = _list.Text;
    }

    private void ShowKeyStatus(string? first)
    {
        var saved = _keys.HasKey;
        _forget.IsEnabled = saved;
        var state = saved ? "A key is saved. Leave the box empty to use it." : "No key saved. It is saved when you press the button.";
        _keyStatus.Text = first is null ? state : first + " " + state;
    }

    /// <summary>The key to use: the one typed (saved first), else the saved one. Null, with the reason shown, when there is none.</summary>
    private string? TakeKey()
    {
        if (_key.Password.Trim().Length > 0)
        {
            var typed = _key.Password.Trim();
            if (_keys.Save(typed) is { } why) { _status.Text = why; return null; }
            _key.Clear();
            ShowKeyStatus(null);
            return typed;
        }
        if (_keys.Load() is { } saved) return saved;
        _status.Text = _keys.HasKey ? "The saved key cannot be read. Press \"Forget key\" and paste it again." : "Enter your API key first.";
        return null;
    }

    private async Task BuildAsync()
    {
        if (_running is not null) return;
        _result.Children.Clear();
        _unused = false;
        var pasted = _list.Text;
        if (AiParts.Prepare(pasted, out _) is { } bad) { _status.Text = bad; return; } // before the key, and before any call
        if (TakeKey() is not { } key) return;

        using var cancel = new CancellationTokenSource();
        _running = cancel;
        _build.IsEnabled = _forget.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        _status.Text = "Asking Claude… This can take a few minutes.";
        _elapsed.Restart();
        _timer.Start();
        _log.Info("AI case: asking Claude (the parts list only)");
        try
        {
            var client = new ClaudeCaseClient(key);
            var result = await Task.Run(() => AiCaseBuilder.BuildAsync(client, pasted, cancel.Token), cancel.Token);
            _timer.Stop();
            ShowResult(result);
            _unused = result.Design is not null;
            if (result.Design is not null) _log.Info($"AI case: got a model with {result.Design.Mounts.Count} fan positions");
            else _log.Error($"AI case: no model ({result.LogText ?? "refused before sending"})");
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Cancelled. A request already sent may still be charged to your key.";
        }
        catch (Exception ex) // whatever else goes wrong here must not take the tray down
        {
            _status.Text = "Something went wrong. Try again.";
            _log.Error($"AI case: failed ({ex.GetType().Name})");
        }
        finally
        {
            _timer.Stop();
            _running = null;
            _build.IsEnabled = true;
            _cancel.Visibility = Visibility.Collapsed;
            _forget.IsEnabled = _keys.HasKey;
        }
    }

    /// <summary>The model Claude described, with everything Gust changed in it. Also drawn by the snapshot.</summary>
    internal void ShowResult(AiCaseResult result)
    {
        _result.Children.Clear();
        if (result.Design is not { } d) { _status.Text = result.Error ?? "No model."; return; }
        _status.Text = "";
        _result.Children.Add(Head(d.CaseName));
        _result.Children.Add(Words(Summary(d), bright: true));
        if (d.Radiator is not null) _result.Children.Add(Words("Where the radiator sits is a guess. Wrong spot? Change it in the 3D view, in the Radiator list."));
        if (result.Notes.Count > 0)
        {
            _result.Children.Add(Words("Gust changed these before using the answer:"));
            foreach (var note in result.Notes) _result.Children.Add(Words("• " + note));
        }
        _result.Children.Add(Words("Claude answers from what it knows and does not look anything up, so check it against your case. Using it saves the model and places your unplaced fans; you can drag any fan afterwards."));
        var use = new Button { Content = "Use this model", Style = TryFindResource("Primary") as Style, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        use.Click += (_, _) =>
        {
            if (_send(s => TrayCommands.UseDesign(s, d))) { _unused = false; Close(); }
            else _status.Text = "Not saved, or not all of it: you chose No, Gust could not reach its service, or it refused the model. Look at your case in the 3D view before you try again.";
        };
        _result.Children.Add(use);
        Dispatcher.BeginInvoke(use.BringIntoView, DispatcherPriority.Loaded);
    }

    private static string Summary(CaseDesign d)
    {
        var parts = new List<string> { $"{d.WidthMm} × {d.HeightMm} × {d.DepthMm} mm (width, height, depth){(d.DualChamber ? ", two chambers" : "")}" };
        parts.Add(d.Radiator is { } r ? $"{r.LengthMm} mm radiator on the {r.Face}" : d.Cooler == "air" ? "Air cooler" : "No radiator");
        if (d.Gpu is { } g) parts.Add($"Graphics card {g.LengthMm} mm long with {g.Fans} fans");
        var slots = CaseDesignRules.Slots(d);
        parts.Add($"{slots.Count} fan positions: " + string.Join(", ", d.Mounts.GroupBy(m => m.Face).Select(f => $"{f.Count()} {f.Key}")));
        return string.Join(". ", parts) + ".";
    }

    private TextBlock Words(string text, bool bright = false)
    {
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, bright ? "Text" : "Muted");
        return t;
    }

    private TextBlock Head(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 17, FontFamily = Gust.Tray.Ui.Palette.Display, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 0), TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        return t;
    }
}
