using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Storage;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace FrameLink.App.Services;

/// <summary>
/// Thiết bị Bluetooth (mục 6.1): Classic/LE đã ghép qua DeviceWatcher, BLE xung quanh qua
/// BluetoothLEAdvertisementWatcher (tên, RSSI, nhà sản xuất), pin qua GATT Battery Service 0x180F.
/// </summary>
public sealed class BluetoothService : IDisposable
{
    private readonly DeviceRepository _devices;
    private readonly Action<string>? _onSeen;
    private DeviceWatcher? _paired;
    private BluetoothLEAdvertisementWatcher? _ble;
    private readonly Dictionary<string, DateTime> _lastWrite = new();
    private readonly Dictionary<string, string> _deviceIds = new(); // địa chỉ → DeviceInformation.Id

    public bool IsRunning => _paired is not null;
    public event Action? Changed;

    public BluetoothService(DeviceRepository devices, Action<string>? onSeen = null)
    {
        _devices = devices;
        _onSeen = onSeen;
    }

    public void Start(bool scanNearbyBle)
    {
        if (_paired is null)
        {
            var props = new[] { "System.Devices.Aep.DeviceAddress", "System.Devices.Aep.IsConnected", "System.Devices.Aep.Bluetooth.Le.IsConnectable" };
            _paired = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true), props, DeviceInformationKind.AssociationEndpoint);
            _paired.Added += (_, d) => OnPaired(d.Id, d.Name, d.Properties);
            _paired.Updated += (_, u) => OnPairedUpdate(u);
            _paired.Start();

            var lePaired = DeviceInformation.CreateWatcher(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), props, DeviceInformationKind.AssociationEndpoint);
            lePaired.Added += async (_, d) =>
            {
                OnPaired(d.Id, d.Name, d.Properties, DeviceKind.Ble);
                await ReadBatteryAsync(d.Id);
            };
            lePaired.Start();
        }

        if (scanNearbyBle && _ble is null)
        {
            _ble = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            _ble.Received += OnAdvertisement;
            _ble.Start();
        }
    }

    public void StopBleScan()
    {
        _ble?.Stop();
        _ble = null;
    }

    private void OnPaired(string id, string name, IReadOnlyDictionary<string, object> props, string kind = DeviceKind.BtClassic)
    {
        var addr = props.TryGetValue("System.Devices.Aep.DeviceAddress", out var a) ? a?.ToString() : null;
        var connected = props.TryGetValue("System.Devices.Aep.IsConnected", out var c) && c is true;
        if (addr is null) return;
        _deviceIds[NormalizeAddr(addr)] = id;
        var (dev, _) = _devices.Upsert(new DiscoveredDevice(kind, addr, null, string.IsNullOrEmpty(name) ? null : name, null));
        if (!connected) _devices.SetOnline(dev.Id, false); // đã ghép nhưng chưa kết nối
        _onSeen?.Invoke(dev.Mac ?? addr);
        Changed?.Invoke();
    }

    private void OnPairedUpdate(DeviceInformationUpdate u)
    {
        var addr = _deviceIds.FirstOrDefault(kv => kv.Value == u.Id).Key;
        if (addr is null) return;
        if (u.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var c))
        {
            var dev = _devices.List(search: addr).FirstOrDefault();
            if (dev is null) return;
            _devices.SetOnline(dev.Id, c is true);
            Changed?.Invoke();
        }
    }

    private void OnAdvertisement(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        var addr = FormatAddress(args.BluetoothAddress);
        _onSeen?.Invoke(addr);
        lock (_lastWrite)
        {
            if (_lastWrite.TryGetValue(addr, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(30)) return;
            _lastWrite[addr] = DateTime.UtcNow;
        }
        var vendor = args.Advertisement.ManufacturerData.Select(m => Company(m.CompanyId)).FirstOrDefault(v => v is not null);
        var name = string.IsNullOrWhiteSpace(args.Advertisement.LocalName) ? null : args.Advertisement.LocalName;
        try
        {
            _devices.Upsert(new DiscoveredDevice(DeviceKind.Ble, addr, null, name, vendor, args.RawSignalStrengthInDBm));
            Changed?.Invoke();
        }
        catch (Exception ex) { Log.Debug($"BLE upsert: {ex.Message}"); }
    }

    /// <summary>Đọc % pin qua GATT Battery Service (0x180F / 0x2A19). Không phải thiết bị nào cũng có.</summary>
    public async Task<int?> ReadBatteryAsync(string deviceInfoId)
    {
        try
        {
            using var dev = await BluetoothLEDevice.FromIdAsync(deviceInfoId);
            if (dev is null) return null;
            var svc = await dev.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached);
            if (svc.Status != GattCommunicationStatus.Success || svc.Services.Count == 0) return null;
            var chars = await svc.Services[0].GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel);
            if (chars.Status != GattCommunicationStatus.Success || chars.Characteristics.Count == 0) return null;
            var val = await chars.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
            if (val.Status != GattCommunicationStatus.Success) return null;
            var reader = Windows.Storage.Streams.DataReader.FromBuffer(val.Value);
            int pct = reader.ReadByte();
            var addr = FormatAddress(dev.BluetoothAddress);
            _devices.Upsert(new DiscoveredDevice(DeviceKind.Ble, addr, null, dev.Name, null, BatteryPct: pct));
            Changed?.Invoke();
            return pct;
        }
        catch (Exception ex)
        {
            Log.Debug($"Không đọc được pin BLE: {ex.Message}");
            return null;
        }
    }

    public async Task<string> PairAsync(string address)
    {
        if (!_deviceIds.TryGetValue(NormalizeAddr(address), out var id))
        {
            var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(Convert.ToUInt64(NormalizeAddr(address).Replace(":", ""), 16));
            id = ble?.DeviceInformation.Id ?? throw new InvalidOperationException("Không tìm thấy thiết bị Bluetooth này.");
        }
        var info = await DeviceInformation.CreateFromIdAsync(id);
        var r = await info.Pairing.PairAsync();
        return r.Status.ToString();
    }

    public async Task<string> UnpairAsync(string address)
    {
        if (!_deviceIds.TryGetValue(NormalizeAddr(address), out var id)) return "NotFound";
        var info = await DeviceInformation.CreateFromIdAsync(id);
        var r = await info.Pairing.UnpairAsync();
        return r.Status.ToString();
    }

    public static Task OpenSettingsAsync() => Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth")).AsTask();

    public static string FormatAddress(ulong a) =>
        string.Join(':', Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xFF).ToString("X2")));

    private static string NormalizeAddr(string a) => DeviceRepository.NormalizeMac(a) ?? a;

    /// <summary>Bluetooth SIG company identifiers phổ biến.</summary>
    private static string? Company(ushort id) => id switch
    {
        0x0075 => "Samsung", 0x004C => "Apple", 0x0006 => "Microsoft", 0x00E0 => "Google", 0x0157 => "Huami/Xiaomi",
        0x038F => "Xiaomi", 0x0087 => "Garmin", 0x012D => "Sony", 0x009E => "Bose", 0x0171 => "Amazon", 0x02E5 => "Espressif",
        0x0059 => "Nordic", 0x00D2 => "Dialog", 0x0499 => "Ruuvi", 0x0822 => "JBL/Harman",
        _ => null,
    };

    public void Dispose()
    {
        _paired?.Stop();
        StopBleScan();
    }
}
