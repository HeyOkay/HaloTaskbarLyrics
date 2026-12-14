#if NATIVE_LYRICS_UI
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.UI.ViewManagement;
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

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowLongPtrW(nint window, int index, nint value);

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern nint SetActiveWindow(nint window);

    void PickFont()
    {
        if (fontWindow != null) { fontWindow.Activate(); return; }
        try { ShowFontPicker(); }
        catch (Exception ex)
        {
            var failed = fontWindow;
            fontWindow = null;
            EnableWindow(hwnd, true);
            failed?.Close();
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
        ConfigurePickerWindow(pickerWindow, pickerHandle);
        var bitmap = new WriteableBitmap(748, 60);
        var preview = new Image { Source = bitmap, Height = 30, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        var chrome = new PickerChrome(this, pickerWindow, preview);
        var panel = chrome.Panel;
        var search = chrome.Search;
        var list = chrome.List;
        var status = chrome.Status;
        var select = chrome.Select;
        var cancel = chrome.Cancel;
        var add = chrome.Add;
        var folder = chrome.Folder;
        pickerWindow.Content = panel;
        string selected = state.Items["font"].Value ?? "";
        string previous = selected;
        var families = new List<(string Key, string Label, string? Note)>();
        var visible = new List<string>();
        bool accepted = false;
        bool dismissing = false;
        async void Dismiss()
        {
            if (dismissing || fontWindow != pickerWindow) return;
            dismissing = true;
            panel.IsHitTestVisible = false;
            try { await chrome.Fade(false); }
            catch (Exception error) { Debug.WriteLine(error); }
            finally
            {
                if (!closing && fontWindow == pickerWindow)
                {
                    // Give Windows an enabled owner before hiding the active
                    // popup. Never pull Settings forward after an Alt+Tab.
                    EnableWindow(hwnd, true);
                    if (GetForegroundWindow() == pickerHandle) SetActiveWindow(hwnd);
                    try { appWindow.Hide(); }
                    finally { pickerWindow.Close(); }
                }
            }
        }
        chrome.Close.Click += (_, _) => Dismiss();
        appWindow.Closing += (_, e) =>
        {
            if (closing || dismissing || fontWindow != pickerWindow) return;
            e.Cancel = true;
            Dismiss();
        };
        void Report(string message)
        {
            status.Text = message;
            status.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void RevealSelection()
        {
            if (list.SelectedIndex < 0 || !list.IsLoaded) return;
            // Start with a whole row and leave the current font in context.
            int before = Math.Clamp((int)(list.ActualHeight / 80) - 1, 0, 3);
            list.ScrollIntoView(list.Items[Math.Max(0, list.SelectedIndex - before)], ScrollIntoViewAlignment.Leading);
            list.ScrollIntoView(list.SelectedItem);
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
                            var sample = new WriteableBitmap(736, 48);
                            byte[] pixels = catalog.Preview(face.Key, false, dark, 736, 48, face.Label);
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
            RevealSelection();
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
            if (!select.IsEnabled || accepted || dismissing) return;
            accepted = true;
            send(new("font", Font: selected));
            Dismiss();
        }
        select.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Dismiss();
        list.DoubleTapped += (_, _) => Accept();
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { e.Handled = true; Dismiss(); }
            else if (e.Key == VirtualKey.Enter) { e.Handled = true; Accept(); }
        };
        panel.Loaded += (_, _) =>
        {
            if (!dismissing)
            {
                try { _ = chrome.Fade(true); }
                catch (Exception error) { Debug.WriteLine(error); panel.Opacity = 1; }
            }
            search.Focus(FocusState.Programmatic);
            RevealSelection();
        };
        void RefreshTheme(UISettings sender, object args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || fontWindow != pickerWindow) return;
                chrome.ApplyTheme();
                Filter();
            });
        }
        settings.ColorValuesChanged += RefreshTheme;
        void ClosePicker(object sender, WindowEventArgs args) => pickerWindow.Close();
        pickerWindow.Closed += (_, _) =>
        {
            settings.ColorValuesChanged -= RefreshTheme;
            Closed -= ClosePicker;
            fontWindow = null;
            if (closing) return;
            if (!accepted) send(new("fontCancel"));
            EnableWindow(hwnd, true); // Also covers a direct close outside Dismiss.
        };
        Closed += ClosePicker;
        Load();
        pickerWindow.Activate();
        EnableWindow(hwnd, false);
    }
}
#endif
