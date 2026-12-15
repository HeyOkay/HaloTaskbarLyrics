using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using TaskbarLyrics.Preferences.Controls;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    readonly List<Action> bindings = [];
    bool applying;
    StackPanel page = null!;

    // HaloBattery MainWindow.LayoutPage / PageLeft. An unconstrained outer
    // grid fills the ScrollViewer. Only the inner column has a fixed width.
    // Applying MaxWidth to the scroll content itself makes WinUI apply a
    // second centering offset when the viewport changes during rail motion.
    void LayoutPage(double viewport)
    {
        if (closing || page is null || viewport <= 0) return;
        const double contentWidth = 888;
        double width = Math.Min(contentWidth, viewport);
        double inset = 44 * width / contentWidth;
        double space = viewport - width;
        double left = presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized
            ? Math.Clamp((root.ActualWidth - width) / 2 - rail.Width.Value, 0, space)
            : space / 2;
        var padding = new Thickness(inset, 36, inset, 36);
        var margin = new Thickness(left, 0, 0, 0);
        bool resized = page.Width != width || !page.Padding.Equals(padding);
        if (page.Width != width) page.Width = width;
        if (!page.Padding.Equals(padding)) page.Padding = padding;
        if (!page.Margin.Equals(margin)) page.Margin = margin;
        if (resized) InvalidateCardSpotlightGeometry();
        else RequestSpotlightFrame();
    }

    static (string Id, string Title)[] Pages() =>
    [
        ("general", Local("General", "Общие")),
        ("textStyle", L.S("textStyle")),
        ("position", L.S("position")),
        ("lyrics", L.S("lyrics")),
        ("sync", L.S("sync")),
        ("about", Local("About", "О программе"))
    ];

    static string NavigationIcon(string id) => id switch
    {
        "textStyle" => "palette", "position" => "tv-minimal", "lyrics" => "headphones",
        "sync" => "watch", "about" => "info", _ => "sliders-horizontal"
    };

    void RefreshBindings()
    {
        applying = true;
        try { foreach (var refresh in bindings) refresh(); }
        finally { applying = false; }
    }

    void Navigate(string id, bool motion, bool enterAtEnd = false, bool preserveWheelBurst = false)
    {
        ResetPageEntry();
        ResetOverscrollForNavigation();
        ResetContentWheelObservation();
        if (!preserveWheelBurst) wheelNavigationGuard.Reset();
        navigationWheelRemainder = 0;
        current = id;
        if (!cardSpotlightsInitialized)
        {
            InitializeCardSpotlights();
            AttachSpotlightScroll();
            cardSpotlightsInitialized = true;
        }
        ResetCardSpotlights();
        ClearControlSpotlights();
        cards.Clear();
        RefreshNavigation(motion);
        bindings.Clear();
        page = new StackPanel
        {
            Spacing = 12, Padding = new(44, 36, 44, 36),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var heading = Text(Pages().Single(p => p.Id == id).Title, L.Lang == "ru" ? 28 : 30);
        heading.FontFamily = new FontFamily(L.Lang == "ru"
            ? "ms-appx:///Assets/Fonts/Onest-Bold.ttf#Onest"
            : "ms-appx:///Assets/Fonts/Outfit-SemiBold.ttf#Outfit");
        heading.FontWeight = L.Lang == "ru" ? FontWeights.Bold : FontWeights.SemiBold;
        heading.CharacterSpacing = L.Lang == "ru" ? -11 : -10;
        page.Children.Add(heading);
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = true };
        bindings.Add(() =>
        {
            error.Message = state.Error ?? "";
            error.IsOpen = state.Error != null;
            error.Visibility = error.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        });
        page.Children.Add(error);

        switch (id)
        {
            case "general":
                Section(Local("Application", "Приложение"));
                Choice("language", "languages", "en", "ru");
                Choice("theme", "sun-moon", "themeSystem", "themeLight", "themeDark");
                Toggle("autostart", "circle-arrow-up");
                Toggle("startButton", "tv-minimal");
                Toggle("startButtonSound", "headphones", enabledBy: "startButton");
                if (state.Items.ContainsKey("updateCheck"))
                {
                    Section(L.S("updates"));
                    Toggle("updateAuto", "refresh-cw");
                    ActionCard("updateCheck", "download", Local("Check", "Проверить"));
                    ActionCard("updateInstall", "download", Local("Update", "Обновить"));
                }
                break;
            case "textStyle":
                ActionCard("font", "pencil", Local("Choose", "Выбрать"), L.S("fontCaption"));
                Stepper("fontSize", "sliders-horizontal");
                Toggle("bold", "keyboard");
                break;
            case "position":
                Section(Local("Taskbar", "Панель задач"));
                string[] positions = ["dockLeft", "dockIcons", "dockFirstIcon", "dockTray", "dockManual"];
                Choice("ringPosition", "tv-minimal", positions.Where(state.Items.ContainsKey).ToArray());
                Toggle("lock", "mouse", Local("Unlock to drag the lyrics on the taskbar.",
                    "Снимите закрепление, чтобы перетаскивать текст на панели задач."));
                Section(Local("Layout", "Расположение"));
                Stepper("width", "sliders-horizontal");
                Stepper("offsetY", "circle-arrow-up");
                Choice("align", "menu", "alignLeft", "alignCenter", "alignRight");
                break;
            case "lyrics":
                ActionCard("reload", "refresh-cw", Local("Reload", "Обновить"));
                ActionCard("openLrc", "folder-open", Local("Open", "Открыть"), description: "LRC, SRT, WebVTT, TTML, TXT");
                Section(Local("Additional sources", "Дополнительные источники"));
                Toggle("extraLyrics", "headphones", Local(
                    "Send artist and song title for a plain text fallback.",
                    "Передавать исполнителя и название песни для поиска текста без синхронизации."));
                Toggle("extraCovers", "palette", Local(
                    "Send artist and song title to MusicBrainz to find missing album art.",
                    "Передавать исполнителя и название песни в MusicBrainz для поиска обложек."));
                Section(Local("Lyrics panel", "Панель с текстом"));
                Stepper("flyoutReturn", "watch", Local("Return to the current line", "Возврат к текущей строке"),
                    Local("Delay after scrolling through the lyrics.", "Задержка после прокрутки текста."));
                break;
            case "sync":
                Section(Local("Current track", "Текущий трек"));
                ActionCard("late", "plus", Local("Shift forward", "Сдвинуть вперёд"));
                ActionCard("early", "minus", Local("Shift back", "Сдвинуть назад"));
                ActionCard("resetOffset", "refresh-cw", Local("Reset", "Сбросить"));
                Section(Local("All tracks", "Все треки"));
                Choice("ahead", "watch", "lead0", "lead150", "lead300", "lead500", "lead800");
                break;
            case "about":
                var project = Pill(Local("Project on GitHub", "Проект на GitHub"));
                project.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(
                    new Uri("https://github.com/HeyOkay/HaloTaskbarLyrics"));
                Card("HaloTaskbarLyrics", "loader-circle", project, Local("Version ", "Версия ") + state.Version);
                Section(L.S("diagnostics"));
                Toggle("diagLog", "wrench");
                ActionCard("diagOpen", "folder-open", Local("Show", "Показать"));
                break;
        }
        RefreshBindings();
        ShowSettingsPage(motion, enterAtEnd);
    }

    void Section(string title)
    {
        var label = Text(title);
        label.FontWeight = FontWeights.SemiBold;
        label.Margin = new(0, 14, 0, 0);
        page.Children.Add(label);
    }

    Button BuildExitButton()
    {
        var quit = Pill(L.S("exit"));
        quit.HorizontalAlignment = HorizontalAlignment.Right;
        quit.VerticalAlignment = VerticalAlignment.Bottom;
        quit.Margin = new(0, 0, 36, 28);
        quit.Resources["ButtonBackgroundPointerOver"] = Brush(ExitHoverBackground);
        quit.Resources["ButtonBackgroundPressed"] = Brush(ExitPressedBackground);
        quit.Resources["ButtonForegroundPointerOver"] = Brush("#FFFFFF");
        quit.Resources["ButtonForegroundPressed"] = Brush("#FFFFFF");
        quit.Click += (_, _) => send(new("exit"));
        return quit;
    }

    void DecoratePill(ButtonBase button)
    {
        var hover = Brush(dark ? "#3A3A3A" : "#E0E0E0");
        foreach (var prefix in new[] { "Button", "RepeatButton" })
        {
            button.Resources[prefix + "BackgroundPointerOver"] = hover;
            button.Resources[prefix + "BackgroundPressed"] = hover;
            button.Resources[prefix + "ForegroundPointerOver"] = TextBrush;
            button.Resources[prefix + "ForegroundPressed"] = TextBrush;
        }
        EnableControlSpotlight(button);
    }

    Button Pill(string title)
    {
        var button = new Button
        {
            Content = title, FontFamily = BodyFont, FontSize = 13, Height = 30, MinHeight = 30, Padding = new(14, 0, 14, 0),
            CornerRadius = new(15), BorderThickness = new(0), Foreground = TextBrush,
            Background = Brush(dark ? "#303030" : "#ECECEC"), VerticalAlignment = VerticalAlignment.Center
        };
        DecoratePill(button);
        Label(button, title);
        return button;
    }

    void ActionCard(string id, string icon, string caption, string? title = null, string? description = null)
    {
        if (!state.Items.TryGetValue(id, out var item)) return;
        var button = Pill(caption);
        AutomationProperties.SetAutomationId(button, id);
#if NATIVE_LYRICS_UI
        if (id == "font") button.Click += (_, _) => PickFont();
        else
#endif
            button.Click += (_, _) => send(new(id));
        Card(title ?? item.Title, icon, button, description);
    }

    void Toggle(string id, string icon, string? description = null, string? enabledBy = null)
    {
        if (!state.Items.TryGetValue(id, out var item)) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var status = Text("", 13, true);
        var toggle = new SettingToggle(this);
        AutomationProperties.SetAutomationId(toggle, id);
        Label(toggle, item.Title);
        void ShowStatus(bool value) => status.Text = value ? Local("On", "Вкл.") : Local("Off", "Выкл.");
        void Changed()
        {
            bool value = toggle.IsChecked == true;
            ShowStatus(value);
            if (!applying) send(new(id, Desired: value));
        }
        toggle.Checked += (_, _) => Changed();
        toggle.Unchecked += (_, _) => Changed();
        bindings.Add(() =>
        {
            bool value = state.Items[id].Checked;
            if (enabledBy != null)
            {
                toggle.IsEnabled = state.Items[enabledBy].Checked;
                status.Opacity = toggle.IsEnabled ? 1 : .5;
            }
            toggle.IsChecked = value;
            ShowStatus(value);
        });
        row.Children.Add(status);
        row.Children.Add(toggle);
        Card(item.Title, icon, row, description);
    }

    void Stepper(string id, string icon, string? title = null, string? description = null)
    {
        var label = title ?? state.Items[id].Title;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var value = Text("", 14);
        value.MinWidth = 58;
        value.TextAlignment = TextAlignment.Center;
        bindings.Add(() => value.Text = state.Items[id].Value ?? "");
        RepeatButton StepButton(int direction)
        {
            var button = new RepeatButton
            {
                Content = LucideIcon(direction < 0 ? "minus" : "plus", 16),
                Height = 30, Width = 30, MinHeight = 30, MinWidth = 30, Interval = 105, Delay = 450,
                CornerRadius = new(15), Padding = new(0), BorderThickness = new(0),
                Background = Brush(dark ? "#303030" : "#ECECEC")
            };
            DecoratePill(button);
            Label(button, (direction < 0 ? Local("Decrease", "Уменьшить") : Local("Increase", "Увеличить")) + " · " + label);
            AutomationProperties.SetAutomationId(button, id + (direction < 0 ? ".decrease" : ".increase"));
            button.Click += (_, _) => send(new(id, direction));
            return button;
        }
        row.Children.Add(StepButton(-1));
        row.Children.Add(value);
        row.Children.Add(StepButton(1));
        row.PointerWheelChanged += (_, e) =>
        {
            var input = e.GetCurrentPoint(row).Properties;
            if (input.IsHorizontalMouseWheel || input.MouseWheelDelta == 0) return;
            send(new(id, Math.Sign(input.MouseWheelDelta)));
            e.Handled = true;
        };
        Card(label, icon, row, description);
    }

    void Choice(string key, string icon, params string[] choices)
    {
        var box = PillComboBox();
        AutomationProperties.SetAutomationId(box, key);
        foreach (var id in choices) box.Items.Add(state.Items[id].Title);
        FitComboBox(box);
        bool awaitingSelection = false;
        bindings.Add(() =>
        {
            awaitingSelection = false;
#if NATIVE_LYRICS_UI
            if (key == "align") box.IsEnabled = state.Items["dockManual"].Checked;
#endif
            if (!box.IsDropDownOpen) box.SelectedIndex = Array.FindIndex(choices, id => state.Items[id].Checked);
        });
        box.SelectionChanged += (_, _) =>
        {
            if (applying || box.SelectedIndex < 0) return;
            awaitingSelection = true;
            send(new(choices[box.SelectedIndex], Desired: true));
        };
        // The overlay may acknowledge a choice just before or after its popup closes.
        box.DropDownClosed += (_, _) => { if (box.IsLoaded && !awaitingSelection) RefreshBindings(); };
        int firstApp = Array.IndexOf(choices, "dockFirstIcon");
        Card(L.S(key), icon, box, detail: firstApp >= 0 ? FirstAppNote(box, firstApp) : null);
    }

    TextBlock FirstAppNote(ComboBox box, int index)
    {
        const string mod = "Start button always on the left";
        string prefix = Local("Requires the Windhawk mod “", "Требуется мод Windhawk «");
        string suffix = Local("”", "»");
        string hint = prefix + mod + suffix;
        var note = Text("", 12, true);
        note.Inlines.Add(new Run { Text = prefix });
        note.Inlines.Add(new Run { Text = mod, FontWeight = FontWeights.SemiBold });
        note.Inlines.Add(new Run { Text = suffix });
        bindings.Add(() =>
        {
            bool selected = state.Items["dockFirstIcon"].Checked;
            note.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetHelpText(box, selected ? hint : "");
        });
        box.DropDownOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (box.IsDropDownOpen && box.ContainerFromIndex(index) is ComboBoxItem item)
                SetControlToolTip(item, hint);
        });
        return note;
    }

    void Card(string title, string icon, FrameworkElement control, string? description = null, TextBlock? detail = null)
    {
        AutomationProperties.SetName(control, title);
        SetActionToolTips(control, title, description ?? "");
        var row = new CardView(this, LucideIcon(icon), Text(title),
            detail ?? (string.IsNullOrEmpty(description) ? null : Text(description, 12, true)), control);
        cards.Add(row);
        page.Children.Add(row);
    }
}
