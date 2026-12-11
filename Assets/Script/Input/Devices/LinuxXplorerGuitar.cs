using System.Runtime.InteropServices;
using PlasticBand.Devices;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace YARG.Input.Devices
{
    // The gamepad state SDL sends on Linux, read as the controls of a guitar
    [StructLayout(LayoutKind.Explicit, Size = 28)]
    internal struct LinuxXplorerGuitarState : IInputStateTypeInfo
    {
        public FourCC format => GamepadState.Format;

        [InputControl(name = "dpad", layout = "Dpad", format = "BIT", bit = 0, sizeInBits = 4)]
        [InputControl(name = "greenFret", layout = "Button", bit = (uint) GamepadButton.South)]
        [InputControl(name = "redFret", layout = "Button", bit = (uint) GamepadButton.East)]
        [InputControl(name = "yellowFret", layout = "Button", bit = (uint) GamepadButton.North)]
        [InputControl(name = "blueFret", layout = "Button", bit = (uint) GamepadButton.West)]
        [InputControl(name = "orangeFret", layout = "Button", bit = (uint) GamepadButton.LeftShoulder)]
        [InputControl(name = "startButton", layout = "Button", bit = (uint) GamepadButton.Start)]
        [InputControl(name = "selectButton", layout = "Button", bit = (uint) GamepadButton.Select, displayName = "Back")]
        [FieldOffset(0)]
        public uint buttons;

        // The right stick's X axis, which rests all the way to the left
        [InputControl(name = "whammy", layout = "Axis",
            parameters = "normalize,normalizeMin=-1,normalizeMax=1,normalizeZero=-1")]
        [FieldOffset(12)]
        public float whammy;

        // The right stick's Y axis
        [InputControl(name = "tilt", layout = "Axis", noisy = true)]
        [FieldOffset(16)]
        public float tilt;
    }

    /// <summary>
    /// A Guitar Hero X-plorer, or a guitar that presents itself as one, on Linux.
    /// </summary>
    /// <remarks>
    /// There is no XInput on Linux to say that an Xbox 360 controller is a guitar. SDL hands it over as a
    /// gamepad, so the only thing that tells it apart is its name.
    /// </remarks>
    [InputControlLayout(stateType = typeof(LinuxXplorerGuitarState), displayName = "Guitar Hero X-plorer")]
    internal class LinuxXplorerGuitar : FiveFretGuitar
    {
        // Must run after PlasticBand has registered FiveFretGuitar, or this layout gets no base layout
        internal static void Register()
        {
            InputSystem.RegisterLayout<LinuxXplorerGuitar>(matches: new InputDeviceMatcher()
                .WithInterface("SDL")
                .WithProduct("RedOctane Guitar Hero X-plorer"));
        }
    }
}
