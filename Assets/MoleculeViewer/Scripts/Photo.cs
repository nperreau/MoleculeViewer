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

            FileBrowser.ShowSaveDialog(PerformTakePhoto, ShowObjects, pickMode: FileBrowser.PickMode.Files, initialFilename:$"{MoleculeNameLoader.Current.CurrentMoleculeName}_{System.DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}.png");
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
