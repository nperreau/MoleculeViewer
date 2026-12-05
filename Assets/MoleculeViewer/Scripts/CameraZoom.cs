using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace MoleculeViewer
{
    /// <summary>
    /// Zooms the camera in and out with the mouse wheel by dollying it along its forward axis
    /// toward/away from the molecule root, keeping the original framing offset.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CameraZoom : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private InputActionAsset inputActions;
        [SerializeField] private string zoomActionPath = "Default/Zoom";

        [Header("References")]
        [SerializeField] private Camera targetCamera;
        [SerializeField] private Transform moleculeRoot;

        [Header("Zoom Feel")]
        [Tooltip("Fraction of the current distance moved per scroll notch.")]
        [SerializeField, Range(0.01f, 0.5f)] private float zoomStep = 0.12f;
        [SerializeField, Min(0.1f)] private float damping = 14f;

        [Header("Limits")]
        [Tooltip("Keep this above the grab collider radius, or drag-to-rotate stops working once the camera is inside it.")]
        [SerializeField, Min(0.01f)] private float minDistance = 6f;
        [SerializeField, Min(0.01f)] private float maxDistance = 40f;

        private InputAction zoomAction;
        private Vector3 pivot;
        private float initialDistance;
        private float targetDistance;
        private float currentDistance;
        private readonly List<RaycastResult> uiHits = new();

        private void Awake()
        {
            if (!targetCamera)
                targetCamera = GetComponent<Camera>() ? GetComponent<Camera>() : Camera.main;

            if (inputActions)
                zoomAction = inputActions.FindAction(zoomActionPath, throwIfNotFound: false);

            if (zoomAction == null)
                Debug.LogWarning($"{nameof(CameraZoom)}: zoom action '{zoomActionPath}' not found.", this);

            if (!targetCamera)
                return;

            Transform cam = targetCamera.transform;
            Vector3 target = moleculeRoot ? moleculeRoot.position : Vector3.zero;

            // Point on the camera's view axis closest to the molecule: zooming moves along this axis,
            // so the existing framing (e.g. the camera's vertical offset) is preserved.
            initialDistance = Mathf.Max(Vector3.Dot(target - cam.position, cam.forward), minDistance);
            pivot = cam.position + cam.forward * initialDistance;

            targetDistance = currentDistance = Mathf.Clamp(initialDistance, minDistance, maxDistance);
        }

        private void Update()
        {
            if (!targetCamera || zoomAction == null)
                return;

            float scroll = zoomAction.ReadValue<float>();

            if (!Mathf.Approximately(scroll, 0f) && !IsPointerOverScrollableUI())
            {
                // Scroll magnitude differs by platform/settings (±1 or ±120 per notch), so normalize it.
                float notches = Mathf.Clamp(scroll, -1f, 1f);
                targetDistance *= 1f - notches * zoomStep;
                targetDistance = Mathf.Clamp(targetDistance, minDistance, maxDistance);
            }

            currentDistance = Mathf.Lerp(
                currentDistance,
                targetDistance,
                1f - Mathf.Exp(-damping * Time.deltaTime)
            );

            Transform cam = targetCamera.transform;
            cam.position = pivot - cam.forward * currentDistance;
        }

        // Only UI that consumes the wheel itself (scroll views, dropdown lists) blocks zooming,
        // so full-screen panels or labels under the cursor don't disable it.
        private bool IsPointerOverScrollableUI()
        {
            EventSystem eventSystem = EventSystem.current;
            if (!eventSystem || Mouse.current == null)
                return false;

            var pointerData = new PointerEventData(eventSystem) { position = Mouse.current.position.ReadValue() };
            uiHits.Clear();
            eventSystem.RaycastAll(pointerData, uiHits);

            foreach (RaycastResult hit in uiHits)
            {
                if (ExecuteEvents.GetEventHandler<IScrollHandler>(hit.gameObject))
                    return true;
            }

            return false;
        }

        public void ResetZoom()
        {
            targetDistance = currentDistance = Mathf.Clamp(initialDistance, minDistance, maxDistance);

            if (targetCamera)
                targetCamera.transform.position = pivot - targetCamera.transform.forward * currentDistance;
        }

        private void OnValidate()
        {
            if (maxDistance < minDistance)
                maxDistance = minDistance;
        }
    }
}
