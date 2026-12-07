using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace HelperBar;

public sealed partial class IslandWindow
{
    private AppAudioService? appAudio;
    private readonly AudioLaneSelection laneSelection = new();
    private AppAudioState? appAudioFixture;
    private Button? voiceRouteButton, mediaRouteButton;
    private Popup? appAudioPopup;
    private StackPanel? appAudioRows;
    private TextBlock? appAudioHint;
    private Button? appAudioSource;
    private bool appPickerVoice, appPickerSources;
    private string? appPickerKey, appPickerMessage;
    private string[]? appExpectedOutputs;
    private double appRouteAt, lastAppPopupRefresh;
    private string appPopupSignature = "";
    private AppAudioState ApplicationAudio => appAudioFixture ?? appAudio?.State ?? AppAudioState.Empty;
    private void InitializeAudioLaneControls()
    {
        Button Create(bool voice)
        {
            Button button = null!;
            button = Ui.Button("", () => ShowAppAudioPicker(voice, button), "Вибрати вихід застосунку", scaleOnHover: false);
            button.Width = 26; button.Height = button.MinHeight = 26; button.Padding = new Thickness(0);
            button.BorderThickness = new Thickness(0); button.Background = Ui.Brush(voice ? "#1C2D2A" : "#2B2335");
            button.Content = new TextBlock { Text = "\uE767", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, Foreground = Ui.Brush(voice ? "#AADED3" : "#D0BAEF") };
            button.Visibility = Visibility.Collapsed; ToolTipService.SetInitialShowDelay(button, 250);
            Canvas.SetZIndex(button, 4); stage.Children.Add(button); return button;
        }
        voiceRouteButton = Create(true); mediaRouteButton = Create(false);
    }
    private void UpdateAppAudioFrame(double dt)
    {
        surface.AudioLanes = laneSelection.Update(ApplicationAudio, surface.Media, renderClock.Elapsed.TotalSeconds);
        var enabled = settings.AudioReactive && !settings.ReducedMotion;
        surface.VoiceMeter.Step(surface.AudioLanes.Voice, dt, settings.AudioSensitivity, enabled);
        surface.MediaMeter.Step(surface.AudioLanes.Media, dt, settings.AudioSensitivity, enabled);
        mediaAudio.Follow(enabled ? surface.AudioLanes.Media : null);
        musicMotion.Step(mediaAudio.Snapshot, dt, settings.AudioSensitivity, enabled);
    }
    private void PositionAudioLaneControls()
    {
        var visible = !surface.Expanded && surface.ShowCompactMusic && surface.Open < .02 && !fullscreenQuietApplied;
        Position(voiceRouteButton, surface.AudioLanes.Voice, surface.VoiceBounds, true);
        Position(mediaRouteButton, surface.AudioLanes.Media, surface.MediaBounds, false);
        if (!visible && appAudioPopup != null) CloseAppAudioPicker();
        if (appAudioPopup?.IsOpen == true && renderClock.Elapsed.TotalSeconds - lastAppPopupRefresh > .25)
        { lastAppPopupRefresh = renderClock.Elapsed.TotalSeconds; RenderAppAudioRows(); }
        void Position(Button? button, AppAudio? app, Rect bounds, bool voice)
        {
            if (button == null) return;
            button.Visibility = visible && app != null ? Visibility.Visible : Visibility.Collapsed;
            if (button.Visibility != Visibility.Visible || app == null) return;
            Canvas.SetLeft(button, bounds.Right - 35); Canvas.SetTop(button, bounds.Y + (bounds.Height - 26) / 2);
            var devices = outputService?.State.Devices ?? Array.Empty<AudioOutput>();
            var output = app.OutputIds.Length == 1 ? devices.FirstOrDefault(d => d.Id == app.OutputIds[0]) : null;
            ((TextBlock)button.Content).Text = output?.Headphones == true ? "\uE7F6" : "\uE767";
            var name = "Вихід для «" + app.Name + "»: " + (output?.Name ?? (app.OutputIds.Length > 1 ? "кілька пристроїв" : "застосунок не відтворює звук"));
            button.ToolTip = name + "\nНатисни, щоб вибрати навушники або колонки";
            AutomationProperties.SetName(button, name); button.IsEnabled = appAudio?.Busy != true;
        }
    }
    private void ShowAppAudioPicker(bool voice, Button anchor)
    {
        if (appAudioPopup?.IsOpen == true) { CloseAppAudioPicker(); return; }
        var app = voice ? surface.AudioLanes.Voice : surface.AudioLanes.Media;
        if (app == null) return;
        CloseAudioOutputs(); hoverTime = 0; appPickerVoice = voice; appPickerKey = app.Key; appPickerMessage = null;
        appExpectedOutputs = null; appPickerSources = false; appPopupSignature = "";
        var heading = Ui.Text(voice ? "Голосовий канал" : "Музика й браузер", 15, voice ? "#B7E8DC" : "#DEC8F8", true);
        var close = Ui.Button("×", CloseAppAudioPicker, "Закрити вибір виходу", scaleOnHover: false);
        close.Width = 28; close.Height = close.MinHeight = 28; close.Padding = new Thickness(0); close.BorderThickness = new Thickness(0);
        var header = new DockPanel { Margin = new Thickness(3, 0, 0, 9) }; DockPanel.SetDock(close, Dock.Right); header.Children.Add(close); header.Children.Add(heading);
        appAudioSource = Ui.Button("", () => { appPickerSources = !appPickerSources; RenderAppAudioRows(true); }, "Вибрати застосунок для цього каналу", scaleOnHover: false);
        appAudioSource.HorizontalContentAlignment = HorizontalAlignment.Left; appAudioSource.FontSize = 11; appAudioSource.Padding = new Thickness(9, 7, 9, 7); appAudioSource.BorderThickness = new Thickness(0); appAudioSource.Margin = new Thickness(0, 0, 9, 8);
        appAudioRows = new StackPanel();
        var scroll = new ScrollViewer { Content = appAudioRows, MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        appAudioHint = Ui.Text("", 10, "#AFA0BE"); appAudioHint.Margin = new Thickness(5, 10, 5, 9);
        var mixer = Ui.Button("Мікшер звуку Windows", () => { CloseAppAudioPicker(); Launch("ms-settings:apps-volume"); }, "Відкрити системний мікшер звуку", scaleOnHover: false);
        mixer.FontSize = 11; mixer.MinHeight = 28; mixer.Padding = new Thickness(6, 5, 6, 5); mixer.BorderThickness = new Thickness(0);
        var shell = new Border { Width = 320, Padding = new Thickness(12), CornerRadius = new CornerRadius(17), Background = Ui.Brush("#1B1723"), BorderBrush = Ui.Brush(voice ? "#354C47" : "#4C3A60"), BorderThickness = new Thickness(1), Child = Ui.Column(header, appAudioSource, scroll, appAudioHint, mixer) };
        shell.Resources.MergedDictionaries.Add(Resources); KeyboardNavigation.SetTabNavigation(shell, KeyboardNavigationMode.Cycle);
        shell.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseAppAudioPicker(); e.Handled = true; } };
        appAudioPopup = new Popup { Child = shell, PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 10, AllowsTransparency = true, StaysOpen = false, PopupAnimation = settings.ReducedMotion ? PopupAnimation.None : PopupAnimation.Fade };
        appAudioPopup.Closed += (_, _) => { hoverArmed = false; };
        RenderAppAudioRows(true); appAudioPopup.IsOpen = true; outputService?.Refresh();
        shell.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
    private void RenderAppAudioRows(bool force = false)
    {
        if (appAudioRows == null || appAudioHint == null || appAudioSource == null) return;
        var app = ApplicationAudio.Apps.FirstOrDefault(a => a.Key == appPickerKey);
        var outputs = outputService?.State ?? AudioOutputs.Initial;
        var busy = appAudio?.Busy == true;
        var message = appPickerMessage;
        if (appExpectedOutputs is { Length: > 0 } && app?.Active == true && app.OutputIds.Length > 0)
        {
            if (app.OutputIds.All(id => appExpectedOutputs.Contains(id))) message = "Звук «" + app.Name + "» переключено.";
            else if (renderClock.Elapsed.TotalSeconds - appRouteAt > 2)
                message = "Windows зберегла вибір, але звук ще йде через інший пристрій. У застосунку вибери «За замовчуванням» або перезапусти відтворення.";
        }
        else if (appExpectedOutputs is { Length: > 0 } && app?.Active == false)
            message = "Вихід збережено. Віднови відтворення в застосунку, щоб перевірити звук.";
        var signature = appPickerSources + "|" + appPickerKey + "|" + busy + "|" + message + "|" + string.Join(";", ApplicationAudio.Apps.Select(a => a.Key + a.Active + string.Join(",", a.OutputIds))) + "|" + string.Join(";", outputs.Devices.Select(d => d.Id + d.Name));
        if (!force && signature == appPopupSignature) return; appPopupSignature = signature;
        var focused = (Keyboard.FocusedElement as Button)?.Tag as string;
        appAudioRows.Children.Clear(); appAudioSource.IsEnabled = !busy;
        appAudioSource.Content = HomeLine(appPickerSources ? "‹ Назад до пристроїв" : "Джерело · " + (app?.Name ?? "застосунок закрився") + "  ⌄", 11, "#D6C7E8");
        if (appPickerSources)
        {
            if (app != null)
            {
                var move = Ui.Button(appPickerVoice ? "Перенести вправо · музика" : "Перенести вліво · голос", () =>
                { laneSelection.Choose(!appPickerVoice, app.Key); CloseAppAudioPicker(); }, scaleOnHover: false);
                move.FontSize = 11; move.BorderThickness = new Thickness(0); move.Margin = new Thickness(0, 2, 0, 8); move.IsEnabled = !busy; appAudioRows.Children.Add(move);
            }
            AddSource("Автовибір", null);
            foreach (var candidate in ApplicationAudio.Apps) AddSource(candidate.Name + (candidate.Active ? "" : " · тихо"), candidate.Key);
        }
        else if (app != null)
        {
            // Multiple active render streams are not multiple radio selections.
            // Only a single, confirmed destination earns a checkmark.
            foreach (var output in outputs.Devices)
                AddDevice(output.Name, output.Id, output.Headphones ? "\uE7F6" : "\uE767", app.OutputIds.Length == 1 && app.OutputIds[0] == output.Id, app);
            AddDevice("За замовчуванням Windows", null, "\uE713", false, app);
        }
        else appAudioRows.Children.Add(Ui.Text("Джерело завершило роботу. Вибери інший застосунок.", 12));
        appAudioHint.Text = busy ? "Перемикаємо лише цей застосунок…" : message ?? outputs.Error ?? (appPickerSources ? "Можна вручну вибрати застосунок для лівого або правого каналу." : app?.OutputIds.Length > 1 ? "Застосунок відкрив потоки на кількох пристроях. Обери один вихід для всього застосунку. Якщо він задає вихід сам, вибери в ньому «За замовчуванням»." : "Змінює звук усього застосунку. Вкладки одного браузера можуть мати спільний вихід.");
        if (focused != null) appAudioRows.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focused))?.Focus();
        void AddSource(string name, string? key)
        {
            var row = Ui.Button(name, () => { laneSelection.Choose(appPickerVoice, key); UpdateAppAudioFrame(0); appPickerKey = (appPickerVoice ? surface.AudioLanes.Voice : surface.AudioLanes.Media)?.Key; appPickerSources = false; appPickerMessage = null; appExpectedOutputs = null; RenderAppAudioRows(true); }, name, scaleOnHover: false);
            row.Content = HomeLine(name, 11, "#D6C7E8"); row.Tag = key ?? "auto"; row.HorizontalContentAlignment = HorizontalAlignment.Stretch; row.Margin = new Thickness(0, 2, 0, 2); row.BorderThickness = new Thickness(0); row.IsEnabled = !busy; appAudioRows.Children.Add(row);
        }
        void AddDevice(string name, string? id, string glyph, bool selected, AppAudio sourceApp)
        {
            var row = Ui.Button("", async () => await SelectAppAudioOutput(sourceApp, id), name, scaleOnHover: false);
            row.Tag = id ?? "default"; row.MinHeight = 45; row.Margin = new Thickness(0, 2, 0, 2); row.Padding = new Thickness(9, 6, 9, 6); row.BorderThickness = new Thickness(0); row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Background = Ui.Brush(selected ? appPickerVoice ? "#253E37" : "#382A48" : "#25202E"); row.IsEnabled = !busy;
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(27) }); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            var icon = Ui.Text(glyph, 16, appPickerVoice ? "#B1DCCF" : "#D0B8EA"); icon.FontFamily = new FontFamily("Segoe MDL2 Assets"); grid.Children.Add(icon);
            var text = Ui.Column(HomeLine(name, 11, "#EEE5F8", true), HomeLine(selected ? "Поточний вихід" : id == null ? "Прибрати окремий вихід застосунку" : sourceApp.OutputIds.Contains(id) ? "Є окремий потік застосунку" : "Спрямувати сюди", 9, "#A99AB9")); Grid.SetColumn(text, 1); grid.Children.Add(text);
            var check = Ui.Text(selected ? "✓" : "", 14); Grid.SetColumn(check, 2); grid.Children.Add(check); row.Content = grid;
            AutomationProperties.SetName(row, "Вихід «" + sourceApp.Name + "»: " + name); AutomationProperties.SetItemStatus(row, selected ? "Фактичний вихід" : "Доступний вихід"); appAudioRows.Children.Add(row);
        }
    }
    private async Task SelectAppAudioOutput(AppAudio app, string? endpoint)
    {
        if (appAudio == null || appAudio.Busy || appAudioFixture != null) return;
        appPickerMessage = null; appExpectedOutputs = null;
        var request = appAudio.SelectAsync(app, endpoint); RenderAppAudioRows(true);
        var result = await request;
        if (closed || appAudioPopup?.IsOpen != true || appPickerKey != app.Key) return;
        appPickerMessage = result.Message; appExpectedOutputs = result.Success ? result.ExpectedOutputs : null; appRouteAt = renderClock.Elapsed.TotalSeconds;
        surface.React(result.Applied ? "happy" : "curious", .8); RenderAppAudioRows(true);
    }
    private void CloseAppAudioPicker()
    {
        if (appAudioPopup != null) appAudioPopup.IsOpen = false;
        appAudioPopup = null; appAudioRows = null; appAudioHint = null; appAudioSource = null; appPopupSignature = "";
    }
}
