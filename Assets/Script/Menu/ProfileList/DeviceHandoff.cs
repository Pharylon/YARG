using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UnityEngine.InputSystem;
using YARG.Core;
using YARG.Core.Audio;
using YARG.Core.Logging;
using YARG.Helpers;
using YARG.Input;
using YARG.Input.Bindings;
using YARG.Menu.Filters;
using YARG.Menu.Persistent;
using YARG.Player;

namespace YARG.Menu.ProfileList
{
    /// <summary>
    /// Hands a controller or microphone to a player, taking it from whoever holds it. This is how two players
    /// trade instruments outside the profile menu: each takes the other's.
    /// </summary>
    public static class DeviceHandoff
    {
        // A MIDI channel's copy of a port is left out unless someone holds it
        public static IEnumerable<InputDevice> Controllers => InputSystem.devices.Where(device => device.enabled &&
            !(DeviceIdentity.IsMidiChannelCopy(device) && PlayerContainer.GetControllerUser(device) is null));

        /// <summary>
        /// Gives the player a controller. Only a player left with nothing that plays their game mode switches, to
        /// what the controller plays; the same goes for whoever held it before, with their remaining devices.
        /// </summary>
        public static async UniTask TakeController(YargPlayer player, InputDevice controller)
        {
            var previousHolder = PlayerContainer.GetControllerUser(controller);

            // Asks what a gamepad-like controller is, as the profile menu does
            await ProfileView.AssignController(player, controller);
            if (controller.added && GetGameModeFor(player, controller) is { } mode)
            {
                SetGameMode(player, mode);
            }

            if (previousHolder is not null && previousHolder != player)
            {
                FollowRemainingDevices(previousHolder);
            }

            StatsManager.Instance.UpdateActivePlayers();
        }

        /// <summary>
        /// Trades one of the player's controllers for another player's. Both play what they got, unless it also
        /// plays the mode they are in.
        /// </summary>
        public static async UniTask SwapControllers(YargPlayer player, InputDevice mine, InputDevice theirs)
        {
            var other = PlayerContainer.GetControllerUser(theirs);
            if (other is null || other == player || !player.DeviceInfo.ContainsController(mine))
            {
                return;
            }

            await ProfileView.AssignController(player, theirs);
            await ProfileView.AssignController(other, mine);

            foreach (var (receiver, controller) in new[] { (player, theirs), (other, mine) })
            {
                if (controller.added && GetGameModeFor(receiver, controller, traded: true) is { } mode)
                {
                    SetGameMode(receiver, mode);
                }
            }

            StatsManager.Instance.UpdateActivePlayers();
        }

        /// <summary>
        /// Gives the player a microphone and makes them a vocalist.
        /// </summary>
        /// <returns>False if the microphone could not be opened.</returns>
        public static bool TakeMicrophone(YargPlayer player, InputDeviceInfo microphone)
        {
            var previousHolder = PlayerContainer.GetMicrophoneUser(microphone.Id);
            if (previousHolder is not null && previousHolder != player)
            {
                previousHolder.DeviceInfo.RemoveMicrophone(microphone.Id);
            }

            var device = GlobalAudioHandler.CreateInputDevice(microphone);
            if (device is null)
            {
                YargLogger.LogFormatWarning("Failed to initialize microphone `{0}`.", microphone.DisplayName);
                DialogManager.Instance.ShowMessage("Microphone Error",
                    $"Failed to initialize microphone:\n\n{microphone.DisplayName}\n\nPlease try again or choose a different microphone.");
                return false;
            }

            player.DeviceInfo.AddMicrophone(device);
            SetGameMode(player, GameMode.Vocals);

            if (previousHolder is not null && previousHolder != player)
            {
                FollowRemainingDevices(previousHolder);
            }

            StatsManager.Instance.UpdateActivePlayers();
            return true;
        }

        /// <summary>
        /// The connected microphones, real ones first. Null if the scan failed.
        /// </summary>
        public static async UniTask<List<InputDeviceInfo>> ScanMicrophones()
        {
            try
            {
                // Probing the audio devices is slow
                var found = await UniTask.RunOnThreadPool(() => GlobalAudioHandler.GetAllInputDevices());
                await UniTask.SwitchToMainThread();

                // OrderBy is stable: the system's order within a rank
                return found.OrderBy(GetMicrophoneRank).ToList();
            }
            catch (Exception e)
            {
                YargLogger.LogException(e, "Failed to scan microphones");
                return null;
            }
        }

        // Actual microphones first, then the other inputs, then the system's catch-all devices
        private static int GetMicrophoneRank(InputDeviceInfo microphone)
        {
            string name = microphone.Name ?? "";
            if (name.StartsWith("Default", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Sound Server", StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            if (name.Contains("mic", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            return name.Contains("USB", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        }

        public static void SetGameMode(YargPlayer player, GameMode mode)
        {
            var profile = player.Profile;
            if (profile.GameMode == mode)
            {
                return;
            }

            ProfileSettingsCatalog.ApplyGameModeDefaults(profile, mode);
            player.DeviceInfo.RefreshGameMode();
            FiltersMenu.ResetIntensityFiltersForProfile(profile);
            PlayerContainer.NotifyProfileChanged(profile);
        }

        // Null while anything the player holds still plays their mode: picking up another instrument doesn't
        // change what they play. In a trade only the controller they got counts.
        private static GameMode? GetGameModeFor(YargPlayer player, InputDevice controller, bool traded = false)
        {
            var profile = player.Profile;
            var deviceInfo = player.DeviceInfo;
            bool canPlay = profile.GameMode is GameMode.Vocals
                ? deviceInfo.HasMicrophoneAssigned
                : traded
                    ? deviceInfo.HasGameplayBindingsForController(controller, profile.GameMode)
                    : deviceInfo.HasGameplayBindingsForMode(profile.GameMode);
            if (profile.IsBot || canPlay)
            {
                return null;
            }

            var family = LayoutHelper.InputDeviceToControllerFamily(controller);
            foreach (var mode in BindingsContainer.GetTypicalGameModesForControllerFamily(family))
            {
                if (mode is not GameMode.Vocals && ProfileSettingsCatalog.GAME_MODES.Contains(mode) &&
                    FitsByName(controller, family, mode) && deviceInfo.HasGameplayBindingsForController(controller, mode))
                {
                    return mode;
                }
            }

            return null;
        }

        // A MIDI port is a drum kit or a keyboard, and only its name may say which
        private static bool FitsByName(InputDevice controller, ControllerFamily family, GameMode mode)
        {
            if (family is not ControllerFamily.MidiDevice)
            {
                return true;
            }

            string name = controller.displayName?.ToLowerInvariant() ?? "";
            bool isDrums = name.Contains("drum");
            bool isKeys = name.Contains("key") || name.Contains("piano");
            if (isDrums == isKeys)
            {
                return true;
            }

            return isDrums == (mode is GameMode.FourLaneDrums or GameMode.FiveLaneDrums or GameMode.EliteDrums);
        }

        private static void FollowRemainingDevices(YargPlayer player)
        {
            foreach (var controller in player.DeviceInfo.Controllers)
            {
                if (GetGameModeFor(player, controller) is { } mode)
                {
                    SetGameMode(player, mode);
                    return;
                }
            }
        }
    }
}
