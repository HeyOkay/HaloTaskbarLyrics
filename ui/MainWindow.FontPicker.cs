#if NATIVE_LYRICS_UI
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.System;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    Window? fontWindow;

    [DllImport("user32.dll")]
    static extern bool EnableWindow(nint window, bool enabled);

    void PickFont()
    {
        if (fontWindow != null) { fontWindow.Activate(); return; }
        try { ShowFontPicker(); }
        catch (Exception ex)
        {
            fontWindow?.Close();
            fontWindow = null;
            EnableWindow(hwnd, true);
            if (!closing) ApplyState(state with { Error = ex.Message });
        }
    }

    void ShowFontPicker()
    {
        var catalog = App.Fonts;
        var pickerWindow = fontWindow = new Window { Title = L.S("pickerTitle") };
        var pickerHandle = WinRT.Interop.WindowNative.GetWindowHandle(pickerWindow);
        var appWindow = pickerWindow.AppWindow;
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        var work = CurrentWindowMonitor().Work;
        int Dip(int value) => (int)Math.Round(value * CurrentDpi() / 96d);
        var presenter = (OverlappedPresenter)appWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.PreferredMinimumWidth = Math.Min(work.Width, Dip(440));
        presenter.PreferredMinimumHeight = Math.Min(work.Height, Dip(420));
        int width = Math.Min(work.Width, Dip(500)), height = Math.Min(work.Height, Dip(620));
        appWindow.MoveAndResize(new(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        var panel = new Grid
        {
            Padding = new(16), RequestedTheme = root.RequestedTheme,
            Background = Brush(dark ? "#202020" : "#F3F3F3")
        };
        for (int i = 0; i < 5; i++)
            panel.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var search = new TextBox { PlaceholderText = L.S("searchFonts"), FontSize = 13 };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetAutomationId(search, "font.search");
        AutomationProperties.SetAutomationId(list, "font.families");
        AutomationProperties.SetName(list, L.S("fontCaption"));
        var bitmap = new WriteableBitmap(872, 60);
        var preview = new Image { Source = bitmap, Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
        var frame = new Border
        {
            Margin = new(0, 12, 0, 12), Padding = new(14, 12, 14, 12), CornerRadius = new(6),
            Background = Brush(dark ? "#2D2D2D" : "#FFFFFF"), BorderThickness = new(1),
            BorderBrush = Brush(dark ? "#29FFFFFF" : "#29000000"), Child = preview
        };
        Button MakeButton(string key) => new() { Content = L.S(key), FontSize = 13, Padding = new(14,6,14,6) };
        var add = MakeButton("addFromFile");
        var folder = MakeButton("folder");
        var cancel = MakeButton("cancel");
        var select = MakeButton("select");
        select.Background = Brush(AccentHex);
        select.Foreground = Brush(dark ? "#1A1A1A" : "#FFFFFF");
        AutomationProperties.SetAutomationId(select, "font.select");
        AutomationProperties.SetAutomationId(cancel, "font.cancel");
        ToolTipService.SetToolTip(folder, L.S("folderTip"));
        var footer = new Grid { Margin = new(0,14,0,0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        var confirm = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(add);
        actions.Children.Add(folder);
        confirm.Children.Add(cancel);
        confirm.Children.Add(select);
        footer.Children.Add(actions);
        footer.Children.Add(confirm);
        var status = Text("", 12, true);
        status.Visibility = Visibility.Collapsed;
        Grid.SetRow(frame, 1);
        Grid.SetRow(list, 2);
        Grid.SetRow(status, 3);
        Grid.SetRow(footer, 4);
        panel.Children.Add(search);
        panel.Children.Add(frame);
        panel.Children.Add(list);
        panel.Children.Add(status);
        panel.Children.Add(footer);
        pickerWindow.Content = panel;
        string selected = state.Items["font"].Value ?? "";
        string previous = selected;
        var families = new List<(string Key, string Label, string? Note)>();
        var visible = new List<string>();
        bool accepted = false;
        void Report(string message)
        {
            status.Text = message;
            status.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Filter(bool initial = false)
        {
            list.Items.Clear();
            visible.Clear();
            string query = search.Text.Trim();
            foreach (var face in families)
            {
                if (!face.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                visible.Add(face.Key);
                var name = new TextBlock
                {
                    Text = face.Label, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontFamily = new FontFamily(face.Key.Length == 0 ? "Segoe UI Variable Display" : face.Label)
                };
                if (face.Note == null) list.Items.Add(name);
                else
                {
                    var item = new StackPanel();
                    if (face.Key.StartsWith("user:", StringComparison.Ordinal))
                    {
                        // WinUI cannot resolve a private font by family name.
                        // Draw its label with the same face as the preview.
                        try
                        {
                            var sample = new WriteableBitmap(800, 48);
                            byte[] pixels = catalog.Preview(face.Key, false, dark, 800, 48, face.Label);
                            using (var stream = sample.PixelBuffer.AsStream()) stream.Write(pixels);
                            sample.Invalidate();
                            var image = new Image { Source = sample, Height = 24, HorizontalAlignment = HorizontalAlignment.Left };
                            AutomationProperties.SetName(image, face.Label);
                            item.Children.Add(image);
                        }
                        catch (Exception) { item.Children.Add(name); }
                    }
                    else item.Children.Add(name);
                    item.Children.Add(Text(face.Note, 11, true));
                    list.Items.Add(item);
                }
            }
            int currentIndex = visible.IndexOf(selected);
            list.SelectedIndex = initial && currentIndex < 0 && visible.Count > 0 ? 0 : currentIndex;
            select.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        }
        void Load()
        {
            families.Clear();
            families.Add(("", "Segoe UI Variable", L.S("defaultNote")));
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            foreach (string family in catalog.UserFonts().Distinct(comparer).Order(comparer))
                families.Add(("user:" + family, family, L.S("userNote")));
            foreach (string family in catalog.SystemFonts().Distinct(comparer).Order(comparer))
                families.Add((family, family, null));
            Filter(true);
        }
        list.SelectionChanged += (_, _) =>
        {
            int index = list.SelectedIndex;
            if ((uint)index >= visible.Count) return;
            selected = visible[index];
            select.IsEnabled = true;
            if (previous != selected)
            {
                previous = selected;
                send(new("fontPreview", Font: selected));
            }
            try
            {
                var pixels = catalog.Preview(selected, state.Items["bold"].Checked, dark, bitmap.PixelWidth, bitmap.PixelHeight);
                using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
                bitmap.Invalidate();
                preview.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                preview.Visibility = Visibility.Collapsed;
            }
        };
        search.TextChanged += (_, _) => Filter();
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(catalog.DirectoryPath);
                using var process = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { catalog.DirectoryPath } });
            }
            catch (Exception ex) { Report(ex.Message); }
        };
        add.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, pickerHandle);
                foreach (string extension in new[] { ".ttf", ".otf", ".ttc" }) picker.FileTypeFilter.Add(extension);
                var files = await picker.PickMultipleFilesAsync();
                if (files.Count == 0 || closing || fontWindow != pickerWindow) return;
                string? first = null;
                var errors = new List<string>();
                foreach (var file in files)
                {
                    try
                    {
                        string name = catalog.Import(file.Path);
                        first ??= "user:" + name;
                    }
                    catch (Exception ex) { errors.Add(L.F("addFailed", file.Name, ex.Message)); }
                }
                search.Text = "";
                selected = first ?? selected;
                Load();
                Report(string.Join(Environment.NewLine, errors));
            }
            catch (Exception ex) { Report(ex.Message); }
        };
        void Accept()
        {
            if (!select.IsEnabled || accepted) return;
            accepted = true;
            send(new("font", Font: selected));
            pickerWindow.Close();
        }
        select.Click += (_, _) => Accept();
        cancel.Click += (_, _) => pickerWindow.Close();
        list.DoubleTapped += (_, _) => Accept();
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; pickerWindow.Close(); }
            else if (e.Key == VirtualKey.Enter) { e.Handled = true; Accept(); }
        };
        panel.Loaded += (_, _) =>
        {
            search.Focus(FocusState.Programmatic);
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        };
        void ClosePicker(object sender, WindowEventArgs args) => pickerWindow.Close();
        pickerWindow.Closed += (_, _) =>
        {
            Closed -= ClosePicker;
            fontWindow = null;
            if (closing) return;
            if (!accepted) send(new("fontCancel"));
            EnableWindow(hwnd, true);
            Activate();
        };
        Closed += ClosePicker;
        Load();
        EnableWindow(hwnd, false);
        pickerWindow.Activate();
    }
}
#endif
