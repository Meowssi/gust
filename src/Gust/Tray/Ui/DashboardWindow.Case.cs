using System.Windows;
using Gust.Core.Ipc;
using Gust.Core.Tray;

namespace Gust.Tray.Ui;

/// <summary>
/// The setup wizard, opened from the dashboard (spec §10, §11, §12). The 3D case view is in <c>DashboardWindow.CaseView.cs</c>,
/// which only the AI build compiles: the standard build has the empty hooks here.
/// </summary>
internal sealed partial class DashboardWindow
{
    private WizardWindow? _wizard;

    /// <summary>Wires up the 3D view's buttons (AI build only; the standard build leaves "View case in 3D" hidden).</summary>
    partial void SetUpCaseView();

    partial void UpdateCaseView(State s);

    internal void OpenWizard()
    {
        if (_wizard is { } open) { open.Activate(); return; }
#if GUST_AI
        if (_state?.Case is { } setup && (setup.Slots.Count > 0 || setup.Design is not null)
            && !Ask("You already have a case set up in 3D, with your fans in it. The setup steps can change that; Gust asks again before anything is removed.\n\nOpen setup?"))
            return;
#endif
        var wizard = new WizardWindow(SendIfState, Ask, Resources, OnWizardClosed) { Owner = this };
        _wizard = wizard;
        if (_state is { } s) wizard.OnState(s);
        wizard.Show();
    }

    private void OnWizardClosed()
    {
        _wizard = null;
        Render();
    }

    /// <summary>The 3D view and wizard follow every state. (No first-run banner: the setup stays one click away on the Fans panel.)</summary>
    private void RenderCaseParts(State s)
    {
        UpdateCaseView(s);
        _wizard?.OnState(s);
    }

#if DEBUG
    /// <summary>Debug builds only: the AI build's 3D views, then every wizard step, to PNG files.</summary>
    private static void SaveCaseSnapshots(string directory, Gust.Core.Logging.FileLog log, Gust.Core.Time.IClock clock, State state)
    {
        var window = new DashboardWindow(_ => true, () => { }, log, clock, System.Drawing.SystemIcons.Application)
        {
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false,
        };
        window.Height = 900;
        window.SetTheme(ThemeName.MacDark, save: false);
        window.Show();
        window.OnState(state, canSend: true);
        SaveCaseViewSnapshots(directory, window, state);

        var wizard = new WizardWindow(_ => true, _ => true, window.Resources, () => { })
        {
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false,
        };
        wizard.Show();
        wizard.OnState(state);
        for (var i = 0; i < WizardWindow.StepNames.Length; i++)
        {
            wizard.ShowStep(i);
            wizard.UpdateLayout();
            wizard.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            Save((FrameworkElement)wizard.Content, wizard, Path.Combine(directory, $"wizard-{i + 1}.png"));
        }
        wizard.Close();
        // The wizard again in each glass look, whose page is not one colour.
        foreach (var (theme, label) in new[] { (ThemeName.GlassLight, "glass-light"), (ThemeName.GlassDark, "glass-dark") })
        {
            window.SetTheme(theme, save: false);
            var again = new WizardWindow(_ => true, _ => true, window.Resources, () => { })
            {
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false,
            };
            again.Show();
            again.OnState(state);
            again.ShowStep(0);
            again.UpdateLayout();
            again.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            Save((FrameworkElement)again.Content, again, Path.Combine(directory, $"wizard-{label}.png"));
            again.Close();
        }
        window.CloseForGood();
    }

    static partial void SaveCaseViewSnapshots(string directory, DashboardWindow window, State state);

    private static void Save(FrameworkElement element, Window owner, string path)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(owner);
        var w = Math.Max(1, (int)(element.ActualWidth * dpi.DpiScaleX));
        var h = Math.Max(1, (int)(element.ActualHeight * dpi.DpiScaleY));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle((System.Windows.Media.Brush)owner.FindResource("Page"), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        bitmap.Render(bg);
        // Through a brush, so the element is drawn at 0,0 whatever its place in the window.
        var shot = new System.Windows.Media.DrawingVisual();
        using (var dc = shot.RenderOpen())
        {
            // The view box is the element's own corner: left to itself the brush starts at the first thing drawn, past any margin.
            var area = new Rect(0, 0, element.ActualWidth, element.ActualHeight);
            var brush = new System.Windows.Media.VisualBrush(element) { Viewbox = area, ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute };
            dc.DrawRectangle(brush, null, area);
        }
        bitmap.Render(shot);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
#endif
}
