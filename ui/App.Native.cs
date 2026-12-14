#if NATIVE_LYRICS_UI
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace TaskbarLyrics.Preferences;

// For a library, the XAML compiler emits a separate provider. App.xaml and
// our dynamic templates use built-in WinUI controls, so delegate to WinUI.
public sealed partial class App : IXamlMetadataProvider
{
    IXamlMetadataProvider? provider;
    IXamlMetadataProvider Metadata => provider ??= new Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider();
    public IXamlType GetXamlType(Type type) => Metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => Metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => Metadata.GetXmlnsDefinitions();

    internal static IFontCatalog Fonts { get; private set; } = null!;

    public static int Run(IFontCatalog fonts, Action<string> log)
    {
        Fonts = fonts;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            var app = new App();
            app.UnhandledException += (_, e) => log($"Settings UI: {e.Exception}");
        });
        return Environment.ExitCode;
    }
}

public interface IFontCatalog
{
    string DirectoryPath { get; }
    IEnumerable<string> SystemFonts();
    IEnumerable<string> UserFonts();
    string Import(string path);
    byte[] Preview(string font, bool bold, bool dark, int width, int height, string? label = null);
}
#endif
