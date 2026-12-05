using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace MoleculeViewer
{
    /// <summary>
    /// Zooms the camera in and out with the mouse wheel by dollying it along its forward axis
    /// toward/away from the molecule root, keeping the original framing offset.
    /// Each newly generated molecule is framed automatically so it fits on screen.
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
        [Tooltip("Generator whose molecules are framed automatically. Found in the scene if left empty.")]
        [SerializeField] private RDKit3DGenerator generator;

        [Header("Zoom Feel")]
        [Tooltip("Fraction of the current distance moved per scroll notch.")]
        [SerializeField, Range(0.01f, 0.5f)] private float zoomStep = 0.12f;
        [SerializeField, Min(0.1f)] private float damping = 14f;

        [Header("Limits")]
        [Tooltip("Keep this above the grab collider radius, or drag-to-rotate stops working once the camera is inside it.")]
        [SerializeField, Min(0.01f)] private float minDistance = 6f;
        [Tooltip("Raised automatically when a molecule needs more room to fit on screen.")]
        [SerializeField, Min(0.01f)] private float maxDistance = 40f;

        [Header("Auto-Fit")]
        [Tooltip("Room left around a newly generated molecule: 1 fits it edge to edge.")]
        [SerializeField, Min(1f)] private float fitMargin = 1.15f;
        [Tooltip("How far beyond the fitted distance the user can still zoom out.")]
        [SerializeField, Min(1f)] private float zoomOutBeyondFit = 1.5f;
        [Tooltip("Gap kept between the camera and the molecule's bounds (which the grab collider grows to match), so drag-to-rotate keeps working.")]
        [SerializeField, Min(0f)] private float boundsClearance = 1f;

        private InputAction zoomAction;
        private Vector3 pivot;
        private Vector2 framingOffset;
        private float initialDistance;
        private float homeDistance;
        private float targetDistance;
        private float currentDistance;
        private float zoomMin;
        private float zoomMax;
        private readonly List<RaycastResult> uiHits = new();

        private void Awake()
        {
            if (!targetCamera)
                targetCamera = GetComponent<Camera>() ? GetComponent<Camera>() : Camera.main;

            if (!generator)
                generator = FindAnyObjectByType<RDKit3DGenerator>();

            if (inputActions)
                zoomAction = inputActions.FindAction(zoomActionPath, throwIfNotFound: false);

            if (zoomAction == null)
                Debug.LogWarning($"{nameof(CameraZoom)}: zoom action '{zoomActionPath}' not found.", this);

            zoomMin = minDistance;
            zoomMax = maxDistance;

            if (!targetCamera)
                return;

            Transform cam = targetCamera.transform;
            Vector3 target = moleculeRoot ? moleculeRoot.position : Vector3.zero;

            // Point on the camera's view axis closest to the molecule: zooming moves along this axis,
            // so the existing framing (e.g. the camera's vertical offset) is preserved.
            initialDistance = Mathf.Max(Vector3.Dot(target - cam.position, cam.forward), minDistance);
            pivot = cam.position + cam.forward * initialDistance;

            // Where the molecule sits relative to the view axis, used to keep it inside the frame when fitting.
            Vector3 offset = target - pivot;
            framingOffset = new Vector2(Vector3.Dot(offset, cam.right), Vector3.Dot(offset, cam.up));

            homeDistance = initialDistance;
            targetDistance = currentDistance = Mathf.Clamp(initialDistance, zoomMin, zoomMax);
        }

        private void OnEnable()
        {
            if (generator)
                generator.MoleculeBoundsChanged += OnMoleculeBoundsChanged;
        }

        private void OnDisable()
        {
            if (generator)
                generator.MoleculeBoundsChanged -= OnMoleculeBoundsChanged;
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
                targetDistance = Mathf.Clamp(targetDistance, zoomMin, zoomMax);
            }

            currentDistance = Mathf.Lerp(
                currentDistance,
                targetDistance,
                1f - Mathf.Exp(-damping * Time.deltaTime)
            );

            Transform cam = targetCamera.transform;
            cam.position = pivot - cam.forward * currentDistance;
        }

        private void OnMoleculeBoundsChanged(float radius, bool isNewMolecule)
        {
            if (!targetCamera)
                return;

            float fitDistance = GetFitDistance(radius * fitMargin);

            zoomMin = Mathf.Max(minDistance, radius + boundsClearance + targetCamera.nearClipPlane);
            zoomMax = Mathf.Max(maxDistance, fitDistance * zoomOutBeyondFit, zoomMin);

            if (isNewMolecule)
            {
                // Zoom out for molecules that don't fit, but keep the designed framing for smaller ones.
                homeDistance = Mathf.Clamp(Mathf.Max(fitDistance, initialDistance), zoomMin, zoomMax);
                targetDistance = homeDistance;
            }
            else
            {
                // Only the atom size changed: keep the user's zoom, within the new limits.
                targetDistance = Mathf.Clamp(targetDistance, zoomMin, zoomMax);
            }
        }

        // Distance along the view axis at which a sphere of this radius, centered on the molecule root,
        // fits inside both the vertical and horizontal field of view.
        private float GetFitDistance(float radius)
        {
            float halfVertical = targetCamera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            float halfHorizontal = Mathf.Atan(Mathf.Tan(halfVertical) * targetCamera.aspect);

            return Mathf.Max(
                FitDistanceForHalfAngle(radius, halfVertical, Mathf.Abs(framingOffset.y)),
                FitDistanceForHalfAngle(radius, halfHorizontal, Mathf.Abs(framingOffset.x))
            );
        }

        // The sphere touches a frustum side plane when its center is radius / cos(angle) away from the plane
        // along the screen axis; the offset from the view axis moves it closer to one of the two planes.
        private static float FitDistanceForHalfAngle(float radius, float halfAngle, float offset)
            => (radius / Mathf.Cos(halfAngle) + offset) / Mathf.Tan(halfAngle);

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

        /// <summary>Returns to the framing chosen for the current molecule.</summary>
        public void ResetZoom()
        {
            targetDistance = currentDistance = Mathf.Clamp(homeDistance, zoomMin, zoomMax);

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
