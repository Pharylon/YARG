#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using YARG.Core.Logging;
using static YARG.Input.WindowsNative;

namespace YARG.Input
{
    /// <summary>
    /// Finds out which USB device an XInput controller is, for <see cref="DeviceIdentity"/>.
    /// </summary>
    /// <remarks>
    /// The input system only knows a controller's XInput slot. The Xbox 360 driver (xusb22) knows which USB
    /// device, with its serial number, each of its controllers is, and lights the player LED of the slot
    /// XInput gave it. Asking the driver for each controller's LED therefore tells which slot it's in,
    /// without a button press. The driver's requests are undocumented; the layouts are those used by
    /// reimplementations of XInput.
    /// </remarks>
    public static class WindowsDeviceIdentifier
    {
        private const float SCAN_INTERVAL_SECONDS = 1f;

        private static readonly Guid GUID_DEVINTERFACE_XUSB = new("EC87F1E3-C13B-4100-B5F7-8B84D54260CB");
        private const uint IOCTL_XUSB_GET_INFORMATION = 0x80006000;
        private const uint IOCTL_XUSB_GET_LED_STATE = 0x8000E008;
        private const ushort XUSB_REQUEST_VERSION = 0x0101;

        private static readonly List<InputDevice> _unidentified = new();
        private static readonly Dictionary<uint, UsbDevice> _bySlot = new();
        private static readonly HashSet<uint> _ambiguousSlots = new();

        private static bool _started;
        private static bool _rescan = true;
        private static float _nextScanTime;

        public static void Start()
        {
            if (_started)
            {
                return;
            }

            _started = true;
            _rescan = true;
            InputSystem.onDeviceChange += OnDeviceChange;
        }

        public static void Stop()
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            InputSystem.onDeviceChange -= OnDeviceChange;
        }

        private static void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            switch (change)
            {
                case InputDeviceChange.Added:
                    _rescan = true;
                    break;
                case InputDeviceChange.Removed:
                    DeviceIdentity.ClearUsbIdentity(device);
                    _rescan = true;
                    break;
            }
        }

        /// <summary>
        /// Call once per input update.
        /// </summary>
        public static void Update()
        {
            if (!_started)
            {
                return;
            }

            _unidentified.Clear();
            foreach (var device in InputSystem.devices)
            {
                if (!DeviceIdentity.HasUsbIdentity(device) && WindowsUsbNames.TryGetUserIndex(device, out _))
                {
                    _unidentified.Add(device);
                }
            }

            // A controller's LED only settles a moment after it's connected, so keep asking while some
            // controller is unidentified
            if (_unidentified.Count == 0 || (!_rescan && Time.unscaledTime < _nextScanTime))
            {
                return;
            }

            _rescan = false;
            _nextScanTime = Time.unscaledTime + SCAN_INTERVAL_SECONDS;

            try
            {
                Scan();
            }
            catch (Exception e)
            {
                YargLogger.LogException(e, "Could not look for the USB devices of the connected controllers");
            }
        }

        private static void Scan()
        {
            _bySlot.Clear();
            _ambiguousSlots.Clear();
            foreach (var usb in GetUsbDevices(GUID_DEVINTERFACE_XUSB))
            {
                bool found = TryGetSlot(usb, out uint slot, out string details);
                WindowsUsbNames.LogOnce($"Xbox driver device {usb.InstanceId}: {details}");
                if (found && !_bySlot.TryAdd(slot, usb))
                {
                    _ambiguousSlots.Add(slot);
                }
            }

            foreach (var device in _unidentified)
            {
                if (!WindowsUsbNames.TryGetUserIndex(device, out uint slot) || _ambiguousSlots.Contains(slot) ||
                    !_bySlot.TryGetValue(slot, out var usb))
                {
                    continue;
                }

                // Make sure the slot holds the same kind of device, in case the LED and the slot disagree
                if (WindowsUsbNames.TryGetVendorProduct(slot, out ushort vendorId, out ushort productId) &&
                    (vendorId != usb.VendorId || productId != usb.ProductId))
                {
                    WindowsUsbNames.LogOnce($"XInput slot {slot} is {vendorId:x4}:{productId:x4}, but the " +
                        $"controller with that LED is {usb.VendorId:x4}:{usb.ProductId:x4}; not identifying it");
                    continue;
                }

                Bind(device, slot, usb);
            }
        }

        private static void Bind(InputDevice device, uint slot, UsbDevice usb)
        {
            string product = usb.Product is { } name && !DeviceIdentity.IsGenericProductName(name)
                ? name
                : device.displayName;

            YargLogger.LogInfo($"Controller {device.displayName} (XInput slot {slot}) is USB device {product} " +
                $"(serial {usb.Serial ?? "none"}, port {usb.Port ?? "unknown"})");

            DeviceIdentity.SetUsbIdentity(device, new DeviceIdentity.UsbIdentity(product, usb.Serial, usb.Port));
        }

        /// <summary>
        /// The XInput slot of a wired controller, from the player LED its driver lit.
        /// </summary>
        private static bool TryGetSlot(UsbDevice usb, out uint slot, out string details)
        {
            slot = 0;
            var handle = CreateFile(usb.InterfacePath, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle == INVALID_HANDLE_VALUE)
            {
                details = $"could not open it (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})";
                return false;
            }

            try
            {
                // Version (WORD), number of controllers behind it (BYTE), ..., vendor and product ID
                var information = new byte[12];
                if (!DeviceIoControl(handle, IOCTL_XUSB_GET_INFORMATION, null, 0, information,
                    (uint) information.Length, out uint informationSize, IntPtr.Zero))
                {
                    details = $"no information (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})";
                    return false;
                }

                string informationHex = BitConverter.ToString(information, 0, (int) informationSize);
                int count = informationSize >= 3 ? information[2] : 0;
                if (count != 1)
                {
                    // A wireless receiver, with one USB device (and serial number) for several controllers
                    details = $"information {informationHex}, {count} controllers; not using it";
                    return false;
                }

                // In: version (WORD), index of the controller behind this device (BYTE).
                // Out: version (WORD), LED state (BYTE).
                var request = new byte[] { XUSB_REQUEST_VERSION & 0xFF, XUSB_REQUEST_VERSION >> 8, 0 };
                var led = new byte[3];
                if (!DeviceIoControl(handle, IOCTL_XUSB_GET_LED_STATE, request, (uint) request.Length, led,
                    (uint) led.Length, out uint ledSize, IntPtr.Zero) || ledSize < 3)
                {
                    details = $"information {informationHex}, no LED state " +
                        $"(error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}, {ledSize} bytes)";
                    return false;
                }

                int state = led[2];
                bool found = TryGetSlotFromLed(state, out slot);
                details = $"information {informationHex}, LED state {state} " +
                    (found ? $"(slot {slot})" : "(no slot yet)");
                return found;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        // The Xbox 360 LED patterns: 2-5 flash and then light quadrant 1-4, 6-9 light quadrant 1-4. The rest
        // (off, blinking, rotating) say nothing about the slot.
        private static bool TryGetSlotFromLed(int state, out uint slot)
        {
            slot = state switch
            {
                >= 2 and <= 5 => (uint) (state - 2),
                >= 6 and <= 9 => (uint) (state - 6),
                _ => uint.MaxValue,
            };
            return slot != uint.MaxValue;
        }
    }
}
#endif
