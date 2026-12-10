using System.Runtime.InteropServices;

namespace BlueDrop.Bluetooth;

internal sealed class BluetoothRadioManager : IDisposable
{
    private IntPtr _hRadio = IntPtr.Zero;
    private bool _initialDiscoverableState;
    private bool _changedDiscoverableState;

    public bool HasRadio => _hRadio != IntPtr.Zero;
    public string RadioName { get; private set; } = "Unknown PC";
    public string RadioAddress { get; private set; } = string.Empty;
    public bool IsConnectable => _hRadio != IntPtr.Zero && NativeMethods.BluetoothIsConnectable(_hRadio);
    public bool IsDiscoverable => _hRadio != IntPtr.Zero && NativeMethods.BluetoothIsDiscoverable(_hRadio);

    public bool Initialize()
    {
        CloseRadio();

        var findParams = new NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS>()
        };

        IntPtr hFind = NativeMethods.BluetoothFindFirstRadio(ref findParams, out IntPtr hRadio);
        if (hFind == IntPtr.Zero || hRadio == IntPtr.Zero)
        {
            RadioName = Environment.MachineName;
            return false;
        }

        NativeMethods.BluetoothFindRadioClose(hFind);
        _hRadio = hRadio;

        var radioInfo = new NativeMethods.BLUETOOTH_RADIO_INFO
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_RADIO_INFO>()
        };
        if (NativeMethods.BluetoothGetRadioInfo(_hRadio, ref radioInfo) == 0)
        {
            RadioName = string.IsNullOrWhiteSpace(radioInfo.szName) ? Environment.MachineName : radioInfo.szName.Trim();
            RadioAddress = FormatBtAddr(radioInfo.address);
        }
        else
        {
            RadioName = Environment.MachineName;
        }

        _initialDiscoverableState = NativeMethods.BluetoothIsDiscoverable(_hRadio);
        return true;
    }

    public bool EnsureConnectable()
    {
        if (_hRadio == IntPtr.Zero) return false;
        if (NativeMethods.BluetoothIsConnectable(_hRadio)) return true;
        return NativeMethods.BluetoothEnableIncomingConnections(_hRadio, true);
    }

    public bool SetDiscoverable(bool enabled)
    {
        if (_hRadio == IntPtr.Zero) return false;
        bool ok = NativeMethods.BluetoothEnableDiscovery(_hRadio, enabled);
        if (ok && enabled && !_initialDiscoverableState)
        {
            _changedDiscoverableState = true;
        }
        return ok;
    }

    public string ResolveDeviceName(ulong btAddr)
    {
        if (btAddr == 0) return "Bluetooth Device";

        if (_hRadio != IntPtr.Zero)
        {
            var info = new NativeMethods.BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_DEVICE_INFO>(),
                Address = btAddr
            };
            if (NativeMethods.BluetoothGetDeviceInfo(_hRadio, ref info) == 0 && !string.IsNullOrWhiteSpace(info.szName))
            {
                return info.szName.Trim();
            }
        }

        return FormatBtAddr(btAddr);
    }

    public static string FormatBtAddr(ulong addr)
    {
        byte[] bytes = BitConverter.GetBytes(addr);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public void RestoreInitialState()
    {
        if (_hRadio != IntPtr.Zero && _changedDiscoverableState)
        {
            NativeMethods.BluetoothEnableDiscovery(_hRadio, _initialDiscoverableState);
            _changedDiscoverableState = false;
        }
    }

    private void CloseRadio()
    {
        if (_hRadio != IntPtr.Zero)
        {
            NativeMethods.CloseHandle(_hRadio);
            _hRadio = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        RestoreInitialState();
        CloseRadio();
        GC.SuppressFinalize(this);
    }
}
