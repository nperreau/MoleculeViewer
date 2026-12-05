using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using JetBrains.Annotations;
using SimpleFileBrowser;
using UnityEngine;

namespace MoleculeViewer
{
    public class Photo : MonoBehaviour
    {
        public List<GameObject> objectsToHide;

        [field: SerializeField]
        private Camera camera;

        public Camera Camera
        {
            get => camera ? camera : Camera.main;
            set => camera = value;
        }

        public void TakePhoto()
        {
            HideObjects();

            FileBrowser.SetFilters(true, new FileBrowser.Filter("Images", ".png"));
            FileBrowser.SetDefaultFilter(".png");

            FileBrowser.ShowSaveDialog(PerformTakePhoto, ShowObjects, pickMode: FileBrowser.PickMode.Files, initialFilename: BuildFileName());
        }

        private const string FallbackFileName = "Molecule";
        private const int MaxNameLength = 100;

        // Characters invalid in file names on any desktop OS, so a photo taken on one platform
        // can be copied to another. Path.GetInvalidFileNameChars only lists the current OS's.
        private static readonly HashSet<char> InvalidFileNameChars =
            new(Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*"));

        private static string BuildFileName()
        {
            string timestamp = System.DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            return $"{SanitizeFileName(MoleculeNameLoader.Current ? MoleculeNameLoader.Current.CurrentMoleculeName : null)}_{timestamp}.png";
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return FallbackFileName;

            var chars = name.Trim().Select(c => InvalidFileNameChars.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
            string sanitized = new string(chars);

            // Long IUPAC names can exceed path length limits.
            if (sanitized.Length > MaxNameLength)
                sanitized = sanitized.Substring(0, MaxNameLength);

            // Windows does not allow names that end in a dot or a space.
            sanitized = sanitized.TrimEnd('.', ' ');

            return string.IsNullOrEmpty(sanitized) ? FallbackFileName : sanitized;
        }

        private void PerformTakePhoto([NotNull] string[] paths) => StartCoroutine(PhotoRoutine(paths.First()));

        void HideObjects()
        {
            foreach (GameObject go in objectsToHide.Where(go => go))
                go.SetActive(false);
        }

        void ShowObjects()
        {
            foreach (GameObject go in objectsToHide.Where(go => go))
                go.SetActive(true);
        }
        
        private IEnumerator PhotoRoutine([NotNull] string path)
        {
            Texture2D screenShot = null;

            try
            {
                // 1. Give the file browser a frame to close, then wait until that frame is fully rendered
                yield return null;
                yield return new WaitForEndOfFrame();

                // 2. Capture exactly what is on screen: the molecule camera plus the stacked UI camera
                // (molecule name and formula), already post-processed and color-corrected.
                // Rendering the camera stack into a RenderTexture does not include the world-space UI
                // drawn by the overlay camera, so the screen is captured instead.
                screenShot = ScreenCapture.CaptureScreenshotAsTexture();

                // The back buffer's alpha is not meaningful; keep photos fully opaque as before
                Color32[] pixels = screenShot.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i].a = 255;
                screenShot.SetPixels32(pixels);

                // 3. Encode and save
                byte[] bytes = screenShot.EncodeToPNG();
                File.WriteAllBytes(path, bytes);

                Debug.Log($"Screenshot saved at: {path}");
            }
            finally
            {
                if (screenShot)
                    Destroy(screenShot);

                ShowObjects();
            }
        }
    }
}
