using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace HomeKeeper.UI;

public partial class MainWindow
{
    private (string Root, string Folder)? photoLocation;
    private readonly List<Bitmap> thumbnails = [];
    private bool addingPhotos;
    private Bitmap? preview;

    private async void AddPhotos(object? sender, RoutedEventArgs args)
    {
        if (addingPhotos || viewModel.Browser.Card.PhotoLocation is not { } location)
            return;

        addingPhotos = true;
        WindowContent.IsEnabled = false;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Выберите фотографии",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Фотографии JPEG и PNG")
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png"]
                }]
            });
            if (files.Count == 0)
                return;

            var errors = new List<string>();
            foreach (var file in files)
            {
                using (file)
                {
                    try
                    {
                        string source = file.TryGetLocalPath()
                            ?? throw new InvalidDataException("Выберите файл в файловой системе Windows.");
                        await Task.Run(() => ObjectPhotos.Import(location.Root, location.Folder, source, staged =>
                        {
                            using var thumbnail = ReadThumbnail(staged);
                        }));
                    }
                    catch (Exception error) when (IsPhotoError(error))
                    {
                        errors.Add($"Не удалось добавить «{file.Name}». {error.Message}");
                    }
                }
            }

            ShowPhotos();
            RefreshCover(location.Folder);
            if (errors.Count > 0)
            {
                PhotoMessage.Text = errors[0];
                if (errors.Count > 1)
                    PhotoMessage.Text += $" Снимков с ошибками: {errors.Count}.";
            }
        }
        catch (Exception error) when (IsPhotoError(error) ||
                                      error is System.Runtime.InteropServices.COMException)
        {
            PhotoMessage.Text = $"Не удалось выбрать фотографии. {error.Message}";
        }
        finally
        {
            WindowContent.IsEnabled = true;
            addingPhotos = false;
        }
    }

    private void ShowPhotos()
    {
        ClearPhotos();
        PhotoMessage.Text = null;
        photoLocation = viewModel.Browser.Card.PhotoLocation;
        if (photoLocation is not { } location)
            return;

        try
        {
            foreach (string path in ObjectPhotos.Read(location.Root, location.Folder))
            {
                string name = Path.GetFileName(path);
                var button = new Button { Content = name };
                AutomationProperties.SetName(button, $"Открыть фото «{name}»");
                ToolTip.SetTip(button, name);
                try
                {
                    var thumbnail = ReadThumbnail(path);
                    thumbnails.Add(thumbnail);
                    if (preview is null)
                        SelectPhoto(path);
                    button.Content = new Image { Source = thumbnail, Width = 84, Height = 72, Stretch = Stretch.Uniform };
                }
                catch (Exception error) when (IsPhotoError(error))
                {
                    PhotoMessage.Text = $"Не удалось прочитать «{name}». {error.Message}";
                }

                button.Click += (_, _) =>
                {
                    if (SelectPhoto(path))
                        OpenPhoto(location, path);
                };
                PhotoList.Children.Add(button);
            }
        }
        catch (Exception error) when (IsPhotoError(error))
        {
            PhotoMessage.Text = $"Не удалось прочитать фотографии. {error.Message}";
        }
    }

    private bool SelectPhoto(string path)
    {
        try
        {
            if (photoLocation is not { } location)
                return false;
            Warehouse.CheckCatalogFolder(location.Root, location.Folder);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Файл фотографии заменён ссылкой.");
            using var stream = File.OpenRead(path);
            var next = Bitmap.DecodeToWidth(stream, 600);
            PreviewImage.Source = next;
            preview?.Dispose();
            preview = next;
            viewModel.Browser.Card.SelectedPhoto = path;
            PhotoPreview.IsVisible = true;
            return true;
        }
        catch (Exception error) when (IsPhotoError(error))
        {
            PhotoMessage.Text = $"Не удалось прочитать «{Path.GetFileName(path)}». {error.Message}";
            return false;
        }
    }

    private void OpenPreview(object? sender, RoutedEventArgs args)
    {
        if (photoLocation is { } location && viewModel.Browser.Card.SelectedPhoto is { } path)
            OpenPhoto(location, path);
    }

    private void OpenPhoto((string Root, string Folder) location, string path)
    {
        try
        {
            Warehouse.CheckCatalogFolder(location.Root, location.Folder);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Файл фотографии заменён ссылкой.");
            using var stream = File.OpenRead(path);
            LargePhoto.Source = new Bitmap(stream);
            PhotoTitle.Text = Path.GetFileName(path);
            PhotoViewer.IsVisible = true;
            WarehousePanel.IsEnabled = false;
            CatalogPanel.IsHitTestVisible = false;
            ClosePhotoButton.Focus();
        }
        catch (Exception error) when (IsPhotoError(error))
        {
            PhotoMessage.Text = $"Не удалось открыть «{Path.GetFileName(path)}». {error.Message}";
        }
    }

    private void ClosePhoto(object? sender, RoutedEventArgs args) => ClosePhoto();

    protected override void OnKeyDown(KeyEventArgs args)
    {
        if (PhotoViewer.IsVisible && args.Key == Key.Escape)
        {
            ClosePhoto();
            args.Handled = true;
        }
        base.OnKeyDown(args);
    }

    private void ClosePhoto()
    {
        if (!PhotoViewer.IsVisible)
            return;

        PhotoViewer.IsVisible = false;
        WarehousePanel.IsEnabled = true;
        CatalogPanel.IsHitTestVisible = true;
        var bitmap = LargePhoto.Source as Bitmap;
        LargePhoto.Source = null;
        bitmap?.Dispose();
    }

    private void ClearPhotos()
    {
        ClosePhoto();
        PreviewImage.Source = null;
        PhotoPreview.IsVisible = false;
        preview?.Dispose();
        preview = null;
        viewModel.Browser.Card.SelectedPhoto = null;
        PhotoList.Children.Clear();
        foreach (var thumbnail in thumbnails)
            thumbnail.Dispose();
        thumbnails.Clear();
    }

    private static Bitmap ReadThumbnail(string path)
    {
        using var stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, 96);
    }

    private static bool IsPhotoError(Exception error) =>
        Warehouse.IsStorageError(error) || error is InvalidOperationException;
}
