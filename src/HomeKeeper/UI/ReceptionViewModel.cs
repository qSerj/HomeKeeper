using System.Text.Json;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HomeKeeper.Inbox;
using QRCoder;

namespace HomeKeeper.UI;

internal sealed partial class ReceptionViewModel(BrowserViewModel browser) : ObservableObject
{
    private PackageReceiver? receiver;
    [ObservableProperty] private bool receptionVisible;
    [ObservableProperty] private bool receiving;
    [ObservableProperty] private bool receptionBusy;
    [ObservableProperty] private string receptionLabel = "Приём…";
    [ObservableProperty] private string? receptionMessage;
    [ObservableProperty] private HomeAddress[] addresses = [];
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartReceptionCommand))]
    private HomeAddress? selectedAddress;
    [ObservableProperty] private Bitmap? pairingImage;

    [RelayCommand]
    private void ShowReception()
    {
        ReceptionVisible = true;
        if (Receiving)
            return;

        try
        {
            Addresses = HomeAddress.Available();
            SelectedAddress = Addresses.FirstOrDefault();
            ReceptionMessage = SelectedAddress is null
                ? "Нет частного IPv4-адреса. Подключитесь к домашней сети и откройте приём снова."
                : "Выберите домашнюю сеть. По HTTP ключ и материалы передаются открыто.";
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            Addresses = [];
            SelectedAddress = null;
            ReceptionMessage = "Не удалось получить адреса сетевых адаптеров.";
        }
    }

    [RelayCommand]
    private void HideReception() => ReceptionVisible = false;

    private bool CanStartReception() => SelectedAddress is not null;

    [RelayCommand(CanExecute = nameof(CanStartReception))]
    private async Task StartReception()
    {
        if (SelectedAddress is not { } address || browser.WarehousePath is not { } root ||
            Receiving || !browser.WarehouseActionsEnabled)
            return;

        ReceptionBusy = browser.WarehouseBusy = true;
        PackageReceiver? pending = null;
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HomeKeeper", "pairing");
            string key = await Task.Run(() =>
            {
                Warehouse.Open(root);
                return PairingKey.LoadOrCreate(root, directory);
            });
            pending = new PackageReceiver(address, key);
            await pending.StartAsync();
            string url = pending.Address;
            string payload = JsonSerializer.Serialize(new { version = 1, url, key });
            using var data = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            using var code = new PngByteQRCode(data);
            using var png = new MemoryStream(code.GetGraphic(6));
            PairingImage = new Bitmap(png);
            receiver = pending;
            pending = null;
            Receiving = true;
            ReceptionLabel = "Приём включён · QR";
            ReceptionMessage = $"{url} · Сопряжение доступно. Пакеты пока не сохраняются.";
        }
        catch (Exception error)
        {
            ReceptionMessage = Warehouse.IsStorageError(error) && pending is null
                ? "Проверьте склад и доступ к локальным настройкам ключа сопряжения."
                : $"Не удалось включить приём. Проверьте адрес и доступность порта {PackageReceiver.Port}.";
        }
        finally
        {
            try
            {
                if (pending is not null)
                    await pending.DisposeAsync();
            }
            finally
            {
                ReceptionBusy = browser.WarehouseBusy = false;
            }
        }
    }

    [RelayCommand]
    internal async Task StopReception()
    {
        if (receiver is null)
            return;

        ReceptionBusy = true;
        try
        {
            await receiver.DisposeAsync();
        }
        finally
        {
            receiver = null;
            var image = PairingImage;
            PairingImage = null;
            image?.Dispose();
            Receiving = false;
            ReceptionLabel = "Приём…";
            ReceptionMessage = null;
            ReceptionVisible = false;
            ReceptionBusy = false;
        }
    }
}
