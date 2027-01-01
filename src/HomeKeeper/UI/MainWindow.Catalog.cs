using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace HomeKeeper.UI;

public partial class MainWindow
{
    private readonly Dictionary<Image, CancellationTokenSource> covers = [];
    private readonly SemaphoreSlim coverReaders = new(2);

    private void RevealSelection()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.Browser.SelectedChild is { } selected)
                (viewModel.Catalog.Tiles ? FolderTiles : FolderList).ScrollIntoView(selected);
        }, DispatcherPriority.Loaded);
    }

    private void CoverViewportChanged(object? sender, EffectiveViewportChangedEventArgs args)
    {
        if (sender is not Image image)
            return;

        if (!args.EffectiveViewport.Intersects(new Rect(image.Bounds.Size)))
            ReleaseCover(image);
        else if (!covers.ContainsKey(image))
            LoadCover(image);
    }

    private void RestoreCover(object? sender, RoutedEventArgs args)
    {
        if (sender is Image image && !covers.ContainsKey(image) &&
            image.TranslatePoint(default, FolderTiles) is { } origin &&
            new Rect(FolderTiles.Bounds.Size).Intersects(new Rect(origin, image.Bounds.Size)))
            LoadCover(image);
    }

    private void UnloadCover(object? sender, RoutedEventArgs args)
    {
        if (sender is Image image)
            ReleaseCover(image);
    }

    private void CoverContextChanged(object? sender, EventArgs args)
    {
        if (sender is Image image)
        {
            ReleaseCover(image);
            LoadCover(image);
        }
    }

    private void ReleaseCover(Image image)
    {
        if (!covers.Remove(image, out var request))
            return;
        image.DataContextChanged -= CoverContextChanged;
        request.Cancel();
        request.Dispose();
        var bitmap = image.Source as Bitmap;
        image.Source = null;
        bitmap?.Dispose();
    }

    private async void LoadCover(Image image)
    {
        var request = new CancellationTokenSource();
        covers.Add(image, request);
        image.DataContextChanged += CoverContextChanged;
        if (image.DataContext is not CatalogFolder folder || viewModel.Browser.WarehousePath is not { } root)
            return;
        var token = request.Token;
        try
        {
            await coverReaders.WaitAsync(token);
            try
            {
                var bitmap = await Task.Run(() =>
                {
                    var path = ObjectPhotos.Read(root, folder.Path).FirstOrDefault();
                    if (path is null || token.IsCancellationRequested)
                        return null;
                    using var stream = File.OpenRead(path);
                    return Bitmap.DecodeToWidth(stream, 240);
                }, token);
                if (token.IsCancellationRequested || image.DataContext != folder)
                    bitmap?.Dispose();
                else
                    image.Source = bitmap;
            }
            finally
            {
                coverReaders.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsPhotoError(error))
        {
            // На плитке остаётся папка. Подробности ошибки показывает карточка.
        }
    }

    private void RefreshCover(string path)
    {
        foreach (var image in covers.Keys.Where(i => i.DataContext is CatalogFolder f && f.Path == path).ToArray())
        {
            ReleaseCover(image);
            LoadCover(image);
        }
    }
}
