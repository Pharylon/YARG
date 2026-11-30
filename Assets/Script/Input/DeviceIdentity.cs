using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using YARG.Core.Logging;

namespace YARG.Input
{
    /// <summary>
    /// What to call an input device, where the input system's own name is too generic (every XInput-style
    /// guitar is an "Xbox 360 Controller") or includes details that change between sessions (a MIDI port's
    /// client number).
    /// </summary>
    public static class DeviceIdentity
    {
        private const string MIDI_INTERFACE = "Minis";

        // The ALSA "client:port" pair in a MIDI port name, e.g. the " 24:0" of
        // "Alesis Drum Module:Alesis Drum Module MIDI 1 24:0 (All Channels)"
        private static readonly Regex _midiClientPortRegex = new(@"\s(\d+):(\d+)(?=\s*(\(|$))");

        /// <summary>
        /// The USB device behind a controller, where the platform can tell (see LinuxDeviceIdentifier and WindowsDeviceIdentifier).
        /// </summary>
        public readonly struct UsbIdentity
        {
            public readonly string Product;
            public readonly string Serial;
            public readonly string Port;

            public UsbIdentity(string product, string serial, string port)
            {
                Product = product;
                Serial = serial;
                Port = port;
            }
        }

        private static readonly Dictionary<InputDevice, UsbIdentity> _usbIdentities = new();
        private static readonly Dictionary<InputDevice, string> _baseNames = new();

        public static bool HasUsbIdentity(InputDevice device) => _usbIdentities.ContainsKey(device);

        public static void SetUsbIdentity(InputDevice device, UsbIdentity identity)
        {
            _usbIdentities[device] = identity;
            _baseNames.Clear();
        }

        public static void ClearUsbIdentity(InputDevice device)
        {
            _usbIdentities.Remove(device);
            _baseNames.Clear();
        }

        static DeviceIdentity()
        {
            // Names and numbering depend on which other devices are present
            InputSystem.onDeviceChange += (_, change) =>
            {
                if (change is InputDeviceChange.Added or InputDeviceChange.Removed)
                {
                    _baseNames.Clear();
                }
            };
        }

        /// <summary>
        /// The name to show for a device: the product's own name where it can be found, and a number
        /// when several connected devices would otherwise read the same.
        /// </summary>
        public static string GetName(InputDevice device)
        {
            string name = GetBaseName(device);

            int index = 0;
            int count = 0;
            foreach (var other in InputSystem.devices)
            {
                if (GetBaseName(other) != name)
                {
                    continue;
                }

                count++;
                if (other == device)
                {
                    index = count;
                }
            }

            return count > 1 && index > 0 ? $"{name} {index}" : name;
        }

        /// <summary>
        /// Whether any button of the device is held right now. For showing which physical device is which.
        /// </summary>
        public static bool IsAnyButtonPressed(InputDevice device)
        {
            if (device is null || !device.added)
            {
                return false;
            }

            foreach (var control in device.allControls)
            {
                if (control is ButtonControl { synthetic: false, isPressed: true })
                {
                    return true;
                }
            }

            return false;
        }

        private static string GetBaseName(InputDevice device)
        {
            if (_baseNames.TryGetValue(device, out string name))
            {
                return name;
            }

            name = device.displayName;
            try
            {
                if (_usbIdentities.TryGetValue(device, out var usb))
                {
                    // The end of the serial number tells two of the same model apart, the same way every session
                    name = usb.Serial is { Length: > 0 } serial
                        ? $"{usb.Product} (\u2026{serial[Math.Max(0, serial.Length - 4)..]})"
                        : usb.Product;
                }
                else if (device.description.interfaceName == MIDI_INTERFACE)
                {
                    name = GetMidiName(device.description.product ?? name);
                }
                else if (GetUsbProductName(device) is { } product && !IsGenericProductName(product))
                {
                    name = product;
                }
            }
            catch (Exception e)
            {
                YargLogger.LogException(e, $"Could not look up the name of {device.displayName}");
            }

            _baseNames[device] = name;
            return name;
        }

        // Many third-party XInput devices pose as Microsoft's own controller and name themselves just
        // "Controller", and a wireless receiver's name is that of the receiver, not the instrument on it.
        // The input system's name says more than these.
        internal static bool IsGenericProductName(string product)
        {
            return product.Equals("Controller", StringComparison.OrdinalIgnoreCase) ||
                product.Equals("Xbox Controller", StringComparison.OrdinalIgnoreCase) ||
                product.Equals("Xbox 360 Controller", StringComparison.OrdinalIgnoreCase) ||
                product.Contains("Receiver", StringComparison.OrdinalIgnoreCase);
        }

        // "Alesis Drum Module:Alesis Drum Module MIDI 1 24:0 (All Channels)" -> "Alesis Drum Module MIDI 1"
        private static string GetMidiName(string portName)
        {
            string name = _midiClientPortRegex.Replace(portName, "");

            int colon = name.IndexOf(':');
            if (colon > 0 && name.Length > colon + 1 &&
                name.AsSpan(colon + 1).StartsWith(name.AsSpan(0, colon), StringComparison.Ordinal))
            {
                name = name[(colon + 1)..];
            }

            // Nearly every port is "(All Channels)"; the name is long enough without it
            const string allChannels = " (All Channels)";
            if (name.EndsWith(allChannels, StringComparison.Ordinal))
            {
                name = name[..^allChannels.Length];
            }

            return name;
        }

#if UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX
        private const string USB_DEVICES = "/sys/bus/usb/devices";

        // The input system (through SDL) names a controller after the driver that took it, so every
        // XInput-style instrument is an "Xbox 360 Controller". The USB device knows better ("CRKD Guitar").
        // The description has nothing that points at one USB device, only the device's version number, so
        // the name is used when every joystick with that version number agrees on it.
        private static string GetUsbProductName(InputDevice device)
        {
            var description = device.description;
            if (description.interfaceName != "SDL" || !int.TryParse(description.version, out int version) ||
                !Directory.Exists(USB_DEVICES))
            {
                return null;
            }

            string wanted = version.ToString("x4");
            string found = null;
            foreach (string usbInterface in Directory.GetDirectories(USB_DEVICES, "*:*"))
            {
                string inputs = Path.Combine(usbInterface, "input");
                if (!Directory.Exists(inputs))
                {
                    continue;
                }

                foreach (string input in Directory.GetDirectories(inputs, "input*"))
                {
                    if (Directory.GetDirectories(input, "js*").Length == 0 ||
                        ReadTrimmed(Path.Combine(input, "id", "version")) != wanted)
                    {
                        continue;
                    }

                    string usbDevice = Path.GetFileName(usbInterface);
                    usbDevice = usbDevice[..usbDevice.IndexOf(':')];
                    string product = ReadTrimmed(Path.Combine(USB_DEVICES, usbDevice, "product"));
                    if (string.IsNullOrEmpty(product) || (found is not null && found != product))
                    {
                        return null;
                    }

                    found = product;
                }
            }

            return found;
        }

        private static string ReadTrimmed(string path)
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
#elif UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static string GetUsbProductName(InputDevice device) => WindowsUsbNames.GetProductName(device);
#else
        private static string GetUsbProductName(InputDevice device) => null;
#endif
    }
}
