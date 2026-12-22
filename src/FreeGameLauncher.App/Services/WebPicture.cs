using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeGameLauncher.Core.Deals;

namespace FreeGameLauncher.App.Services;

/// <summary>
/// <c>WebPicture.Source="{Binding Image}"</c> on a Border paints a web picture as its background.
/// WPF's own downloader stalls on some store hosts, so pictures come through the deals HttpClient instead.
/// </summary>
public static class WebPicture
{
    // shortcut: kept in memory for the app's life (about 60 small pictures); add a limit if the page grows.
    static readonly ConcurrentDictionary<Uri, Task<ImageSource?>> Loaded = new();

    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(Uri), typeof(WebPicture), new PropertyMetadata(null, Changed));

    public static Uri? GetSource(DependencyObject o) => (Uri?)o.GetValue(SourceProperty);
    public static void SetSource(DependencyObject o, Uri? value) => o.SetValue(SourceProperty, value);

    static async void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not Border b) return;
        b.Background = null;
        if (e.NewValue is not Uri u) return;
        var task = Loaded.GetOrAdd(u, LoadAsync);
        var img = await task;
        if (img is null) Loaded.TryRemove(new(u, task)); // try again next time
        else if (GetSource(b) == u) b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
    }

    static async Task<ImageSource?> LoadAsync(Uri u)
    {
        try
        {
            var bytes = await DealsHttp.Client.GetByteArrayAsync(u);
            return await Task.Run(() =>
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                img.DecodePixelWidth = 640;
                img.StreamSource = new MemoryStream(bytes);
                img.EndInit();
                img.Freeze();
                return (ImageSource)img;
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Deal picture failed: {Url}", u);
            return null;
        }
    }
}
