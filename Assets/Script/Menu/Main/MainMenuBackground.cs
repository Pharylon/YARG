using System;
using System.IO;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using YARG.Core.Logging;
using YARG.Helpers;
using YARG.Helpers.Extensions;

namespace YARG.Menu.Main
{
    public class MainMenuBackground : MonoSingleton<MainMenuBackground>
    {
        private static readonly string LoungePath =
            Path.Combine(PathHelper.StreamingAssetsPath, "menu", "lounge.yarground");

        private static readonly Vector3 OUT_OF_SIGHT = new(500f, 0f, 0f);

        [SerializeField]
        private Transform _cameraContainer;
        [SerializeField]
        private Camera _camera;
        [SerializeField]
        private GameObject[] _defaultBackdrop;

        private AssetBundle      _loungeBundle;
        private LoungeBackground _lounge;
        private bool             _isLoungeWanted;
        private bool             _isLoungeShown;
        private Vector2          _cursorOffset;

        private void Start()
        {
            _cameraContainer.transform.position = new Vector3(0, 2f, 0);
            LoadLounge(this.GetCancellationTokenOnDestroy()).Forget();
        }

        private void Update()
        {
            // Move the camera container down
            _cameraContainer.transform.position = Vector3.Lerp(_cameraContainer.transform.position,
                new Vector3(0, 0.5f, 0), Time.deltaTime * 1.5f);

            var mouse = Mouse.current;

            // Get the mouse position
            var mousePos = mouse?.position.ReadValue() ?? Vector2.zero;
            mousePos = _camera.ScreenToViewportPoint(mousePos);

            // Clamp
            mousePos.x = Mathf.Clamp(mousePos.x, 0f, 1f);
            mousePos.y = Mathf.Clamp(mousePos.y, 0f, 1f);

            // Move camera with the cursor, or hold it in place when there is no mouse
            var followRate = mouse != null ? Time.deltaTime * 8f : 0f;
            var transformCache = _camera.transform;
            var initialPos = transformCache.localPosition;
            transformCache.localPosition = initialPos
                .WithX(Mathf.Lerp(initialPos.x, mousePos.x / 4f, followRate))
                .WithY(Mathf.Lerp(initialPos.y, mousePos.y / 3f - 0.25f, followRate));

            if (_lounge != null)
            {
                MoveLoungeCamera(mousePos, followRate / 3f);
            }
        }

        private void LateUpdate()
        {
            // Going from one menu to another hides and shows the lounge within a frame, which must not restart it
            if (_lounge != null && _isLoungeShown != _isLoungeWanted)
            {
                ShowLoungeOrDefaultBackdrop();
            }
        }

        private void MoveLoungeCamera(Vector2 cursor, float followRate)
        {
            // Metres the camera moves between the edges of the screen; more would show past the ends of the set
            const float CURSOR_TRAVEL = 0.12f;

            _cursorOffset = Vector2.Lerp(_cursorOffset, (cursor - Vector2.one / 2f) * CURSOR_TRAVEL, followRate);
            _lounge.CameraMount.localPosition = _cursorOffset;
        }

        private async UniTaskVoid LoadLounge(CancellationToken cancellationToken)
        {
            if (!File.Exists(LoungePath))
            {
                return;
            }

            try
            {
                var prefab = await LoadLoungePrefab(cancellationToken);
                if (prefab == null)
                {
                    YargLogger.LogFormatWarning("'{0}' has no lounge in it", LoungePath);
                    return;
                }

                // Rigs only work on active objects, so the band is seated out of the menu camera's sight
                var lounge = Instantiate(prefab, OUT_OF_SIGHT, Quaternion.identity, transform)
                    .GetComponent<LoungeBackground>();
                await lounge.SeatBand(cancellationToken);

                _lounge = lounge;
                _lounge.StartFadeIn();
                ShowLoungeOrDefaultBackdrop();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                YargLogger.LogException(ex, "Failed to load the menu's lounge");
            }
        }

        private async UniTask<GameObject> LoadLoungePrefab(CancellationToken cancellationToken)
        {
            if (!TryGetLoungeLocation(out var location, out string error))
            {
                YargLogger.LogWarning(error);
                return null;
            }

            _loungeBundle = await AssetBundle.LoadFromFileAsync(location.FilePath, 0, location.BundleOffset);
            if (_loungeBundle == null)
            {
                return null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                _loungeBundle.Unload(true);
                throw new OperationCanceledException(cancellationToken);
            }

            var request = _loungeBundle.LoadAssetAsync<GameObject>(BackgroundHelper.BACKGROUND_PREFAB_PATH.ToLowerInvariant());
            await request;
            cancellationToken.ThrowIfCancellationRequested();
            return request.asset as GameObject;
        }

        private static bool TryGetLoungeLocation(out ContentPackageLocation location, out string error)
        {
            if (!ContentPackageReader.HasMagic(LoungePath))
            {
                return ContentPackageReader.TryGetWholeFileLocation(LoungePath, out location, out error);
            }

            location = default;
            if (!ContentPackageReader.TryOpen(LoungePath, out var package, out error))
            {
                return false;
            }

            using (package)
            {
                return ContentPackageReader.TryGetBundleLocation(package, "Lounge", out location, out error);
            }
        }

        public void SetLoungeVisible(bool isVisible)
        {
            _isLoungeWanted = isVisible;
        }

        private void ShowLoungeOrDefaultBackdrop()
        {
            _isLoungeShown = _isLoungeWanted;
            if (_isLoungeShown)
            {
                _lounge.Show();
            }
            else
            {
                _lounge.gameObject.SetActive(false);
            }

            _camera.enabled = !_isLoungeShown;
            foreach (var backdropObject in _defaultBackdrop)
            {
                backdropObject.SetActive(!_isLoungeShown);
            }
        }

        protected override void SingletonDestroy()
        {
            if (_loungeBundle != null)
            {
                _loungeBundle.Unload(true);
            }
        }
    }
}
