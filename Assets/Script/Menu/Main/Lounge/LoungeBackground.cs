using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering;
using UnityEngine.ResourceManagement.AsyncOperations;
using YARG.Core.Logging;
using YARG.Helpers;
using YARG.Helpers.Extensions;
using YARG.Settings;
using YARG.Venue.Characters;

namespace YARG.Menu.Main
{
    /// <summary>
    /// The root of a 3D scene shown behind the main menu, where the globally assigned band members hang out.
    /// </summary>
    public class LoungeBackground : MonoBehaviour
    {
        private const string VENUE_LAYER_NAME = "Venue";

        [SerializeField]
        private Camera _camera;
        [SerializeField]
        private Transform _cameraMount;
        [Tooltip("Blacks the scene out at full weight.")]
        [SerializeField]
        private Volume _fadeVolume;
        [SerializeField]
        private Color _ambientLight = Color.black;
        [SerializeField]
        private LoungeSeat[] _seats;

        private readonly List<AsyncOperationHandle<GameObject>> _addressableHandles = new();

        private readonly LoungeSong _song = new();
        private readonly List<LoungeCharacter> _characters = new();

        private AmbientMode _menuAmbientMode;
        private Color       _menuAmbientLight;
        private bool        _isAmbientReplaced;

        public Transform CameraMount => _cameraMount;
        public LoungeSong Song => _song;
        public IReadOnlyList<LoungeCharacter> Characters => _characters;

        public void AssignReferences(Camera loungeCamera, Transform cameraMount, Volume fadeVolume,
            Color ambientLight, LoungeSeat[] seats)
        {
            _camera = loungeCamera;
            _cameraMount = cameraMount;
            _fadeVolume = fadeVolume;
            _ambientLight = ambientLight;
            _seats = seats;
        }

        public bool CanStartNodding()
        {
            // People nodding in unison look eerie
            return _characters.All(character => !character.IsNodding);
        }

        public void StartFadeIn()
        {
            _fadeVolume.weight = 1f;
        }

        public void Show()
        {
            gameObject.SetActive(true);
            _camera.enabled = true;

            if (_isAmbientReplaced)
            {
                return;
            }

            _menuAmbientMode = RenderSettings.ambientMode;
            _menuAmbientLight = RenderSettings.ambientLight;
            _isAmbientReplaced = true;

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = _ambientLight;
        }

        private void OnDisable()
        {
            if (!_isAmbientReplaced)
            {
                return;
            }

            RenderSettings.ambientMode = _menuAmbientMode;
            RenderSettings.ambientLight = _menuAmbientLight;
            _isAmbientReplaced = false;
        }

        private void OnDestroy()
        {
            foreach (var handle in _addressableHandles.Where(handle => handle.IsValid()))
            {
                Addressables.Release(handle);
            }
        }

        private void Update()
        {
            const float FADE_IN_SECONDS = 0.9f;

            _song.Update();
            _fadeVolume.weight = Mathf.MoveTowards(_fadeVolume.weight, 0f, Time.deltaTime / FADE_IN_SECONDS);
        }

        public async UniTask SeatBand(CancellationToken cancellationToken)
        {
            var bundles = new List<AssetBundle>();
            var prefabCache = new Dictionary<string, GameObject>();

            try
            {
                foreach (var seat in _seats)
                {
                    var prefab = await LoadCharacter(seat.Type, bundles, prefabCache, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    if (prefab != null)
                    {
                        SeatCharacter(prefab, seat);
                    }
                }
            }
            finally
            {
                // The instrument preview opens the same files, and Unity refuses to open a bundle twice
                foreach (var bundle in bundles.Where(bundle => bundle != null))
                {
                    bundle.Unload(false);
                }
            }
        }

        private async UniTask<GameObject> LoadCharacter(VenueCharacter.CharacterType type,
            List<AssetBundle> bundles, Dictionary<string, GameObject> prefabCache, CancellationToken cancellationToken)
        {
            if (!SettingsManager.Settings.CustomCharacters.TryGetValue(type, out var character))
            {
                return null;
            }

            switch (character.Source)
            {
                case CustomCharacterSource.File:
                    var result = await CharacterPrefabLoader.LoadAsync(character.Identifier, cancellationToken, bundles,
                        prefabCache);
                    if (result.Prefab == null)
                    {
                        YargLogger.LogWarning($"Failed to load the {type} character for the menu: {result.Error}");
                    }

                    return result.Prefab;
                case CustomCharacterSource.Addressable:
                    return await LoadAddressableCharacter(character.Identifier, cancellationToken);
                default:
                    return null;
            }
        }

        private async UniTask<GameObject> LoadAddressableCharacter(string key,
            CancellationToken cancellationToken)
        {
            if (!ContentDiscovery.CanUseRemoteContent())
            {
                return null;
            }

            await ContentDiscovery.WaitForCatalogAsync().AttachExternalCancellation(cancellationToken);

            var (prefab, error) = await ContentDiscovery.TryLoadAddressableAsync(key, _addressableHandles,
                cancellationToken);
            if (prefab == null)
            {
                YargLogger.LogWarning($"Failed to load the character {key} for the menu: {error}");
            }

            return prefab;
        }

        private void SeatCharacter(GameObject prefab, LoungeSeat seat)
        {
            var instance = Instantiate(prefab, transform);
            instance.SetActive(true);
            instance.transform.SetLayerRecursive(LayerMask.NameToLayer(VENUE_LAYER_NAME));

            var venueCharacter = CharacterAssembler.FindCharacter(instance);
            var animator = venueCharacter != null ? venueCharacter.GetComponent<Animator>() : null;
            if (animator == null || !animator.isHuman)
            {
                YargLogger.LogFormatWarning("The {0} character has no humanoid rig and cannot sit in the menu", seat.Type);
                Destroy(instance);
                return;
            }

            // The seat poses the bones itself, starting from the T-pose the prefab was saved in
            animator.enabled = false;
            venueCharacter.enabled = false;

            var character = animator.gameObject.AddComponent<LoungeCharacter>();
            character.Initialize(this, seat, animator);
            _characters.Add(character);
        }
    }
}
