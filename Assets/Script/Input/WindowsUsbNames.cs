#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine.InputSystem;
using YARG.Core.Logging;
using static YARG.Input.WindowsNative;

namespace YARG.Input
{
    /// <summary>
    /// The USB product name of an XInput controller on Windows. The input system only knows the XInput slot,
    /// so every XInput-style instrument is an "Xbox Controller". XInput can tell which USB vendor and product
    /// ID is in a slot, and SetupAPI has the product string from the USB descriptor of each present device.
    /// </summary>
    internal static class WindowsUsbNames
    {
        private static readonly Regex _userIndexRegex = new(@"""userIndex""\s*:\s*(\d+)");

        // What was logged, so a lookup that runs again after every device change doesn't log again
        private static readonly HashSet<string> _logged = new();

        private static XInputGetCapabilitiesExFunc _getCapabilitiesEx;
        private static bool _xinputExMissing;

        public static string GetProductName(InputDevice device)
        {
            if (!TryGetUserIndex(device, out uint userIndex) ||
                !TryGetVendorProduct(userIndex, out ushort vendorId, out ushort productId))
            {
                return null;
            }

            var names = new List<string>();
            foreach (var usb in GetUsbDevices(GUID_DEVINTERFACE_USB_DEVICE))
            {
                if (usb.VendorId == vendorId && usb.ProductId == productId && usb.Product is not null)
                {
                    names.Add(usb.Product);
                }
            }

            // Only when every present device with these IDs agrees on it: there is no telling which of them
            // is in this slot
            string name = null;
            if (names.Count > 0 && names.TrueForAll(n => n == names[0]))
            {
                name = names[0];
            }

            LogOnce($"XInput slot {userIndex} ({device.displayName}) is USB {vendorId:x4}:{productId:x4}, " +
                $"USB names [{string.Join(", ", names)}], using {(name is null ? "none" : $"\"{name}\"")}");

            return name;
        }

        /// <summary>
        /// The XInput slot (0-3) of an XInput device.
        /// </summary>
        public static bool TryGetUserIndex(InputDevice device, out uint userIndex)
        {
            userIndex = 0;
            var description = device.description;
            if (description.interfaceName != "XInput")
            {
                return false;
            }

            var match = _userIndexRegex.Match(description.capabilities ?? "");
            return match.Success && uint.TryParse(match.Groups[1].Value, out userIndex);
        }

        public static bool TryGetVendorProduct(uint userIndex, out ushort vendorId, out ushort productId)
        {
            vendorId = 0;
            productId = 0;
            if (_xinputExMissing)
            {
                return false;
            }

            if (_getCapabilitiesEx is null)
            {
                // The export has no name, only an ordinal, which Mono's DllImport can't bind to
                var module = LoadLibrary("xinput1_4.dll");
                var function = module != IntPtr.Zero
                    ? GetProcAddress(module, new IntPtr(XINPUT_GET_CAPABILITIES_EX_ORDINAL))
                    : IntPtr.Zero;
                if (function == IntPtr.Zero)
                {
                    // Older XInput without the export; keep the input system's name
                    _xinputExMissing = true;
                    YargLogger.LogFormatWarning("XInputGetCapabilitiesEx is not available (error {0}), " +
                        "controllers keep their generic names", Marshal.GetLastWin32Error());
                    return false;
                }

                _getCapabilitiesEx = Marshal.GetDelegateForFunctionPointer<XInputGetCapabilitiesExFunc>(function);
            }

            int result = _getCapabilitiesEx(1, userIndex, 0, out var capabilities);
            if (result != ERROR_SUCCESS)
            {
                return false;
            }

            vendorId = capabilities.VendorId;
            productId = capabilities.ProductId;
            return vendorId != 0 || productId != 0;
        }

        public static void LogOnce(string message)
        {
            if (_logged.Add(message))
            {
                YargLogger.LogInfo(message);
            }
        }
    }

    /// <summary>
    /// The Win32 calls for <see cref="WindowsUsbNames"/> and <see cref="WindowsDeviceIdentifier"/>.
    /// </summary>
    internal static class WindowsNative
    {
        private static readonly Regex _vidPidRegex = new(@"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})\\",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// A present USB device (not one of its interfaces), from its instance ID, e.g.
        /// <c>USB\VID_045E&amp;PID_028E\1EB6572</c>.
        /// </summary>
        public sealed class UsbDevice
        {
            public string InstanceId;
            public ushort VendorId;
            public ushort ProductId;

            /// <summary>The product string from the USB descriptor, or null.</summary>
            public string Product;

            /// <summary>The serial number, or null when Windows made up the last part of the instance ID.</summary>
            public string Serial;

            /// <summary>Where it's plugged in, from the device's location path.</summary>
            public string Port;

            /// <summary>
            /// The path of the device interface it was found by, for <see cref="CreateFile"/>.
            /// </summary>
            public string InterfacePath;
        }

        /// <summary>
        /// The present USB devices with the given device interface class.
        /// </summary>
        public static List<UsbDevice> GetUsbDevices(Guid interfaceClass)
        {
            var devices = new List<UsbDevice>();
            var set = SetupDiGetClassDevs(ref interfaceClass, null, IntPtr.Zero,
                DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE_VALUE)
            {
                return devices;
            }

            try
            {
                var interfaceData = new SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint) Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
                };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceClass, i,
                    ref interfaceData); i++)
                {
                    var info = new SP_DEVINFO_DATA { cbSize = (uint) Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    string path = GetInterfacePath(set, ref interfaceData, ref info);
                    string instanceId = GetInstanceId(set, ref info);
                    if (path is null || instanceId is null)
                    {
                        continue;
                    }

                    var match = _vidPidRegex.Match(instanceId);
                    if (!match.Success)
                    {
                        continue;
                    }

                    // Windows makes up the last part (with '&'s in it) when the device has no serial number
                    string last = instanceId[(instanceId.LastIndexOf('\\') + 1)..];
                    devices.Add(new UsbDevice
                    {
                        InstanceId = instanceId,
                        VendorId = Convert.ToUInt16(match.Groups[1].Value, 16),
                        ProductId = Convert.ToUInt16(match.Groups[2].Value, 16),
                        Product = GetStringProperty(set, ref info, DEVPKEY_Device_BusReportedDeviceDesc)?.Trim() is
                            { Length: > 0 } product ? product : null,
                        Serial = last.Contains('&') ? null : last,
                        Port = GetFirstOfStringListProperty(set, ref info, DEVPKEY_Device_LocationPaths),
                        InterfacePath = path,
                    });
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return devices;
        }

        private static string GetInterfacePath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA interfaceData,
            ref SP_DEVINFO_DATA info)
        {
            SetupDiGetDeviceInterfaceDetail(set, ref interfaceData, IntPtr.Zero, 0, out uint size, IntPtr.Zero);
            if (size == 0)
            {
                return null;
            }

            var detail = Marshal.AllocHGlobal((int) size);
            try
            {
                // SP_DEVICE_INTERFACE_DETAIL_DATA_W: a DWORD then the path; its size counts one WCHAR, padded
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                return SetupDiGetDeviceInterfaceDetail(set, ref interfaceData, detail, size, out _, ref info)
                    ? Marshal.PtrToStringUni(detail + 4)
                    : null;
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }

        private static string GetInstanceId(IntPtr set, ref SP_DEVINFO_DATA info)
        {
            var instanceId = new StringBuilder(512);
            return SetupDiGetDeviceInstanceId(set, ref info, instanceId, instanceId.Capacity, out _)
                ? instanceId.ToString()
                : null;
        }

        private static byte[] GetProperty(IntPtr set, ref SP_DEVINFO_DATA info, DEVPROPKEY key, uint wantedType)
        {
            var buffer = new byte[1024];
            return SetupDiGetDeviceProperty(set, ref info, ref key, out uint type, buffer, (uint) buffer.Length,
                out uint size, 0) && type == wantedType
                ? buffer.AsSpan(0, (int) size).ToArray()
                : null;
        }

        private static string GetStringProperty(IntPtr set, ref SP_DEVINFO_DATA info, DEVPROPKEY key)
        {
            var bytes = GetProperty(set, ref info, key, DEVPROP_TYPE_STRING);
            return bytes is null ? null : Encoding.Unicode.GetString(bytes).TrimEnd('\0');
        }

        private static string GetFirstOfStringListProperty(IntPtr set, ref SP_DEVINFO_DATA info, DEVPROPKEY key)
        {
            var bytes = GetProperty(set, ref info, key, DEVPROP_TYPE_STRING_LIST);
            if (bytes is null)
            {
                return null;
            }

            // Null-separated, ending with two nulls
            string list = Encoding.Unicode.GetString(bytes);
            int end = list.IndexOf('\0');
            string first = end >= 0 ? list[..end] : list;
            return first.Length > 0 ? first : null;
        }

        #region Declarations

        public const int ERROR_SUCCESS = 0;
        private const uint DIGCF_PRESENT = 0x2;
        private const uint DIGCF_DEVICEINTERFACE = 0x10;
        private const uint DEVPROP_TYPE_STRING = 0x12;
        private const uint DEVPROP_TYPE_STRING_LIST = 0x2012;
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x1;
        public const uint FILE_SHARE_WRITE = 0x2;
        public const uint OPEN_EXISTING = 3;
        public static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

        public static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

        private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new()
        {
            fmtid = new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"),
            pid = 4,
        };

        private static readonly DEVPROPKEY DEVPKEY_Device_LocationPaths = new()
        {
            fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            pid = 37,
        };

        // XINPUT_CAPABILITIES followed by the IDs, as SDL declares it
        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_CAPABILITIES_EX
        {
            public byte Type;
            public byte SubType;
            public ushort Flags;
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short ThumbLX;
            public short ThumbLY;
            public short ThumbRX;
            public short ThumbRY;
            public ushort LeftMotorSpeed;
            public ushort RightMotorSpeed;
            public ushort VendorId;
            public ushort ProductId;
            public ushort ProductVersion;
            public ushort Unknown1;
            public uint Unknown2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        // Undocumented export, ordinal 108 of xinput1_4.dll (Windows 8 and later)
        public const int XINPUT_GET_CAPABILITIES_EX_ORDINAL = 108;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int XInputGetCapabilitiesExFunc(uint unknown, uint userIndex, uint flags,
            out XINPUT_CAPABILITIES_EX capabilities);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadLibraryW")]
        public static extern IntPtr LoadLibrary(string fileName);

        // With an ordinal in place of the name (MAKEINTRESOURCE)
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        public static extern IntPtr CreateFile(string fileName, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, byte[] inBuffer,
            uint inBufferSize, byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr parent,
            uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid interfaceClass,
            uint index, ref SP_DEVICE_INTERFACE_DATA interfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,
            ref SP_DEVICE_INTERFACE_DATA interfaceData, IntPtr detail, uint detailSize, out uint requiredSize,
            IntPtr info);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,
            ref SP_DEVICE_INTERFACE_DATA interfaceData, IntPtr detail, uint detailSize, out uint requiredSize,
            ref SP_DEVINFO_DATA info);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "SetupDiGetDeviceInstanceIdW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA info,
            StringBuilder instanceId, int size, out int requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "SetupDiGetDevicePropertyW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA info,
            ref DEVPROPKEY key, out uint type, byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        #endregion
    }
}
#endif
