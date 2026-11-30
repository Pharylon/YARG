# Plan: real controller names (and identity) on Windows

Written on the Linux dev machine for a Claude session on Windows. Nothing here has been built or
tested on Windows. Win32 API details are from memory: check each one against the docs before relying
on it.

## Goal

On Windows, every XInput-style instrument (CRKD guitars, Rock Band and Guitar Hero kits) shows up as
a generic Xbox controller. We want:

1. **Names (the main goal):** show the USB product name ("CRKD Guitar") instead of the generic one.
2. **Identity (optional, later):** tell two identical guitars apart by USB serial number (or USB port
   when there's no serial), so the name can show the end of the serial ("CRKD Guitar (…9698)") and a
   profile can remember one particular guitar.

## What already exists (branch `dev` of the user's fork)

The Linux version is done. Read these first:

- `Assets/Script/Input/DeviceIdentity.cs` holds everything that isn't platform-specific:
  - `GetName(device)`: the displayed name. If several connected devices would read the same, it adds
    a number ("Xbox 360 Controller 1", "… 2"). This already works on Windows.
  - `GetBaseName(device)`: in this order, a known USB identity (product plus the last 4 characters of
    the serial), else the MIDI port name, else `GetUsbProductName(device)`, else
    `device.displayName`.
  - `GetUsbProductName` and `GetMidiSerial` have a Linux body under
    `#if UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX`. In the `#else` branch, which includes
    Windows, both return `null`. **The Windows name lookup goes into that `#else` branch.**
  - `UsbIdentity(Product, Serial, Port)`, `SetUsbIdentity`, `ClearUsbIdentity`, `HasUsbIdentity`
    and the `Identified` event. `GetStableDescription` turns a USB identity into
    `USB|product|serial-or-port:…`, and `BindingSerialization.GetHash` hashes that, so profiles
    remember the device.
- `Assets/Script/Input/LinuxDeviceIdentifier.cs` (about 400 lines) does identity on Linux:
  - It lists joystick nodes under `/sys/bus/usb/devices`, with product, serial and port for each.
  - It matches each Unity device to a node:
    - Directly, when exactly one unidentified device and one free node share the USB version number.
    - Otherwise by a button press: a background thread per node reads `/dev/input/eventN`, and the
      node that reported a press within 0.25 s of the Unity device's press is the match.
  - Then it calls `DeviceIdentity.SetUsbIdentity`.
- `Assets/Script/Input/InputManager.cs` calls `LinuxDeviceIdentifier.Start()` and `Stop()` in
  Initialize and Destroy, and `Update()` in `OnAfterUpdate`, all under the Linux `#if`. The Windows
  identifier hooks in the same way.
- `Assets/Script/Input/Bindings/Serialization/BindingSerialization.cs`: `GetHash` already strips
  `userIndex` from XInput descriptions.

## What Unity gives on Windows

- **XInput devices** (`description.interfaceName == "XInput"`): `capabilities` is JSON with
  `userIndex` (the slot, 0-3), `type`, `subType` (Guitar, GuitarAlternate, GuitarBass, DrumKit, …)
  and `flags`. There's no vendor or product ID, no serial and no device path.
- **HID devices** (`"HID"`): vendor and product IDs and usage in the capabilities, and
  `description.product` usually already holds the device's own name. Names are probably fine already.
  Check this rather than assume it.
- **MIDI** (Minis on WinMM): the port names have no ALSA "client:port" numbers. WinMM cuts names at
  31 characters, and I believe a second identical device gets a "2- " prefix. Check this with the
  Alesis kit. `GetMidiSerial` returning `null` is fine.

**First step on Windows:** log `device.description.ToJson()` for every connected device (InputManager
logs added devices; otherwise add a temporary log). Confirm the shapes above before writing code.

## Step 1: names (start here)

**1. From slot to USB IDs.** Call the undocumented `XInputGetCapabilitiesEx` in `xinput1_4.dll`,
export **ordinal 108**:
- Signature: `DWORD XInputGetCapabilitiesEx(DWORD unk = 1, DWORD userIndex, DWORD flags = 0, XINPUT_CAPABILITIES_EX*)`.
- The struct is `XINPUT_CAPABILITIES` followed by `WORD VendorId, ProductId, ProductVersion, unk;
  DWORD unk2`.
- SDL uses it (search SDL's source for `XInputGetCapabilitiesEx`), so copy the struct layout from
  there.
- Get `userIndex` from the device's capabilities JSON.
- If the export is missing (older xinput), fall back to `null`, which keeps today's behaviour.

**2. From USB IDs to a product name.**
- List present USB devices with SetupAPI: `SetupDiGetClassDevs(GUID_DEVINTERFACE_USB_DEVICE,
  null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE)`.
- For each, get the device instance ID (`SetupDiGetDeviceInstanceId`), e.g.
  `USB\VID_xxxx&PID_yyyy\<serial>`, and keep those matching the VID and PID.
- Read `DEVPKEY_Device_BusReportedDeviceDesc` (`SetupDiGetDeviceProperty`, Windows 8 and later).
  That's the product string from the USB descriptor, which is what Linux reads from `product`.
- Use it only if **every** matching USB device agrees on it, the same rule as the Linux
  `GetUsbProductName`. If they disagree or there's none, return `null`.

**3.** Put this into the `#else` branch of `GetUsbProductName` under
`#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN`. It's cached per device in `_baseNames`, so the
cost is paid once.

Result: "CRKD Guitar 1" / "CRKD Guitar 2" in place of the generic Xbox name. The numbers come from
`GetName` and follow connection order. No identity yet.

## Step 2: identity (only after Step 1 works)

Mirror `LinuxDeviceIdentifier` as `WindowsDeviceIdentifier`.

**1. Nodes.**
- For each USB device from Step 1, take the last part of the instance ID.
- If that part has no `&`, it's the device's own serial.
- If it has `&`, Windows made it up, so there's no serial. Use `DEVPKEY_Device_LocationPaths` (the
  port) instead.

**2. Press source.**
- An XUSB (Xbox 360-style) device also has an "XINPUT compatible HID device" child; its device
  interface path contains `IG_`. List them with `SetupDiGetClassDevs(GUID_DEVINTERFACE_HID, …)`.
- Walk up to the USB parent with `CM_Get_Parent` from the devnode (`SP_DEVINFO_DATA.DevInst`), and
  compare its instance ID to the node's.
- Open the `IG_` path with `CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, …,
  OPEN_EXISTING, FILE_FLAG_OVERLAPPED)` and `ReadFile` reports on a background thread.
- Any change in a report's button bytes counts as a press, which is simpler than Linux's event
  parsing. Store `Stopwatch.GetTimestamp()` the same way.

**3. Matching.**
- Copy `LinuxDeviceIdentifier.Update` and group by VID/PID from `XInputGetCapabilitiesEx` instead of
  by the Linux version number.
- It can only be this one: one unidentified device and one free node with that VID/PID.
- Otherwise one press on one Unity device plus one node that pressed within 0.25 s.

**4. Hook-up.** Hook it into `InputManager` beside the Linux calls, under the Windows `#if`. On
removal, call `ClearUsbIdentity` just as Linux does.

**Fallback if the `IG_` HID can't be opened or read:**
- Keep the "only one it can be" match and skip press matching.
- Log one warning, as Linux does for unreadable nodes.
- Don't use the Raw Input API (`RegisterRawInputDevices`): Unity already registers raw input on its
  own window, and taking it over could break Unity's input.

## Risks and things to check

- **Wireless receivers:** if guitars share one receiver, there's one USB device for several slots,
  and no per-guitar serial or name. If the agreed name is "Xbox 360 Wireless Receiver", don't use
  it.
- **Xbox One / GIP-style controllers** (some newer instruments) may have no `IG_` HID child, so only
  the "only one it can be" match works for them.
- **The `IG_` HID entry** is created by the xusb22 driver; whether every Rock Band or Guitar Hero
  guitar has one, and what its reports contain, is the least certain part.
- **Unity scripting backend:** check whether the Windows build is Mono or IL2CPP. Plain
  `[DllImport]` with `CharSet.Unicode` and `SetLastError = true` works on both; avoid
  `Marshal.GetDelegateForFunctionPointer` tricks where a `DllImport` with `EntryPoint = "#108"`
  will do.
- **Threads:** reader threads must exit when the device goes (`Gone` flag, cancel the overlapped
  read or close the handle), as on Linux.

## Testing on Windows

1. One CRKD guitar: the log shows its description JSON, the name reads "CRKD Guitar", and with
   Step 2 the log line `Controller … is USB device …` appears with no button press.
2. Both guitars: Step 1 shows "CRKD Guitar 1" and "CRKD Guitar 2". With Step 2, after pressing Green
   on each: "CRKD Guitar (…9698)" and "CRKD Guitar (…6572)". Swap which one is switched on first; the
   serial endings must follow the guitar.
3. Unplug one, plug it back in; no stale identity (the name and hash recover).
4. The Alesis drum module: note how the MIDI port names look, and whether two ports get a "2- "
   prefix.
5. An ordinary Xbox gamepad stays "Xbox Controller" (or whatever it was before); nothing regresses.

Effort estimate: Step 1 is about 150 lines of P/Invoke plus the lookup. Step 2 is about the size of
the Linux identifier (about 400 lines) plus a couple of rounds of hardware testing.
