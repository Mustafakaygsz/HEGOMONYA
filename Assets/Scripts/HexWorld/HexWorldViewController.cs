using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Hegomonya.HexWorld
{
    public enum HexWorldViewState { Globe, EnteringMap, FlatMap, LeavingMap }

    /// <summary>
    /// Controls the unified 3D Globe <-> Cloud Descent (1.1s) <-> 2D Hex Map flow.
    /// </summary>
    public class HexWorldViewController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Camera targetCamera;
        [Tooltip("Dağ ve deniz dokuları ile siyasi görünümü mevcut oyundan aktarılan ortak katman materyali.")]
        [SerializeField] private Material mapLayerSource;
        [SerializeField] private bool gameplayInput;
        public MeshRenderer FlatRenderer { get; private set; }
        public Material FlatMaterial => flatMat;
        public float FlatMinSize => flatMinOrthoSize;
        public float FlatMaxSize => flatMaxOrthoSize * WorldScale;
        public float FlatReturnSize => flatZoomOutTriggerOrthoSize * WorldScale;

        // Keep the 3D globe at 2.25x so it stays clear of surrounding planets,
        // while scaling the 2D flat map to 3.5x (~2.42x hex surface area vs 2.25x)
        // without altering map proportions.
        private const float GlobeScale = 2.25f;
        private const float WorldScale = 3.5f;
        private float FlatWidth => flatMapWidth * WorldScale;

        [Header("Globe")]
        [SerializeField] private float globeRadius = 5f;
        [SerializeField] private float globeDefaultDistance = 14.5f;
        [SerializeField] private float globeMinDistance = 6.8f;
        [SerializeField] private float globeMaxDistance = 19.0f;
        [SerializeField] private float globeApproachDistance = 5.65f;
        [SerializeField] private float globeFov = 45f;
        [SerializeField] private float globeDragSensitivity = 0.22f;
        [SerializeField] private float initialFocusLat = 39.0f;
        [SerializeField] private float initialFocusLon = 35.0f;

        [Header("2D Flat Map")]
        [SerializeField] private float flatMapWidth = 40f;
        [SerializeField] private float flatMinOrthoSize = 0.45f;
        [SerializeField] private float flatMaxOrthoSize = 4.6f;
        [SerializeField] private float flatZoomOutTriggerOrthoSize = 4.3f;
        [SerializeField] private float flatEntryOrthoSize = 1.15f;

        [Header("Transition Timings (0.40 + 0.25 + 0.45 = 1.10s)")]
        [SerializeField] private float approachDuration = 0.40f;
        [SerializeField] private float cloudCoverDuration = 0.25f;
        [SerializeField] private float cloudRevealDuration = 0.45f;

        public HexWorldViewState State { get; private set; } = HexWorldViewState.Globe;
        public HexWorldData WorldData { get; private set; }
        public int SelectedRegionId { get; private set; } = -1;

        public event Action<int, HexRegionRuntime> OnRegionSelected;
        public event Action<HexWorldViewState> OnViewStateChanged;

        private GameObject globeRoot, flatRoot, cloudOverlay, spaceRoot;
        private Material globeMat, flatMat, cloudMat, spaceMat;
        private float flatMapHeight;

        private float currentLat, currentLon, currentGlobeDistance, globeVelLat, globeVelLon;
        private float transTimer, transStartLat, transStartLon, transStartDist, transTargetLat, transTargetLon, transTargetOrtho;
        private bool viewSwapped;
        private int pendingRegionId = -1;

        private bool isDragging, pinchActive;
        private Vector2 pointerDownPos, lastPointerPos;
        private float pointerDownTime, lastPinchDist;

        private static readonly int OwnerTexId = Shader.PropertyToID("_OwnerTex");
        private static readonly int RegionTexId = Shader.PropertyToID("_RegionTex");
        private static readonly int PaletteTexId = Shader.PropertyToID("_PaletteTex");
        private static readonly int GridParamsId = Shader.PropertyToID("_GridParams");
        private static readonly int SelectedRegionProp = Shader.PropertyToID("_SelectedRegionId");
        private static readonly int RegionBorderAlphaProp = Shader.PropertyToID("_RegionBorderAlpha");
        private static readonly int CloudCoverageProp = Shader.PropertyToID("_Coverage");

        private void Awake()
        {
            Initialize();
        }

        public bool Initialize()
        {
            if (WorldData != null) return WorldData.IsLoaded;
            if (targetCamera == null) targetCamera = Camera.main;
            WorldData = new HexWorldData();
            if (!WorldData.LoadFromResources()) { enabled = false; return false; }

            flatMapHeight = FlatWidth * ((WorldData.Rows * 1.5f) / (WorldData.Cols * 1.7320508f));
            BuildVisualRig();

            currentLat = Mathf.Clamp(initialFocusLat, WorldData.LatBottom + 5f, WorldData.LatTop - 5f);
            currentLon = initialFocusLon;
            currentGlobeDistance = globeDefaultDistance;

            SetRigVisibility(globe: true, flat: false, clouds: false);
            if (targetCamera != null) { targetCamera.orthographic = false; targetCamera.fieldOfView = globeFov; }
            UpdateGlobeCamera();
            return globeMat != null && flatMat != null && targetCamera != null;
        }

        private void OnDestroy()
        {
            if (globeMat != null) Destroy(globeMat);
            if (flatMat != null) Destroy(flatMat);
            if (cloudMat != null) Destroy(cloudMat);
            if (spaceMat != null) Destroy(spaceMat);
            WorldData?.Dispose();
        }

        private void OnApplicationPause(bool paused) { if (paused) ResetInput(); }
        private void OnApplicationFocus(bool focused) { if (!focused) ResetInput(); }
        private void ResetInput() { isDragging = pinchActive = false; globeVelLat = globeVelLon = 0f; }

        private void BuildVisualRig()
        {
            Shader gs = Shader.Find("Hegomonya/HexWorldGlobe");
            Shader fs = Shader.Find("Hegomonya/HexWorldFlat");
            Shader cs = Shader.Find("Hegomonya/HexCloudTransition");
            if (gs == null || fs == null || cs == null)
            {
                Debug.LogError("[HexWorldViewController] Missing Hegomonya/Hex* shaders.");
                return;
            }

            Vector4 gridParams = new Vector4(WorldData.Cols, WorldData.Rows, WorldData.LatBottom, WorldData.LatTop);
            globeMat = BindSharedData(new Material(gs), gridParams);
            flatMat = BindSharedData(new Material(fs), gridParams);
            cloudMat = new Material(cs);
            cloudMat.SetFloat(CloudCoverageProp, 0f);

            globeRoot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            globeRoot.name = "HexGlobeSphere";
            globeRoot.transform.SetParent(transform, false);
            globeRoot.transform.localScale = Vector3.one * (globeRadius * 2f * GlobeScale);
            MeshRenderer gmr = globeRoot.GetComponent<MeshRenderer>();
            if (gmr != null) gmr.sharedMaterial = globeMat;

            flatRoot = new GameObject("HexFlatMapRoot");
            flatRoot.transform.SetParent(transform, false);
            for (int tile = -1; tile <= 1; tile++)
            {
                GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = $"HexFlatQuad_{tile}";
                q.transform.SetParent(flatRoot.transform, false);
                q.transform.localPosition = new Vector3(tile * FlatWidth, 0f, 0f);
                q.transform.localScale = new Vector3(FlatWidth, flatMapHeight, 1f);
                MeshRenderer qmr = q.GetComponent<MeshRenderer>();
                if (qmr != null) qmr.sharedMaterial = flatMat;
                if (tile == 0) FlatRenderer = qmr;
                Collider qc = q.GetComponent<Collider>();
                if (qc != null) Destroy(qc);
            }

            cloudOverlay = GameObject.CreatePrimitive(PrimitiveType.Quad);
            cloudOverlay.name = "HexCloudTransitionOverlay";
            Collider cc = cloudOverlay.GetComponent<Collider>();
            if (cc != null) Destroy(cc);
            MeshRenderer cmr = cloudOverlay.GetComponent<MeshRenderer>();
            if (cmr != null) cmr.sharedMaterial = cloudMat;
            if (targetCamera != null)
            {
                if (targetCamera.farClipPlane < 250f) targetCamera.farClipPlane = 300f;
                cloudOverlay.transform.SetParent(targetCamera.transform, false);
                cloudOverlay.transform.localRotation = Quaternion.identity;
            }

            BuildSpaceEnvironment();
        }

        private void BuildSpaceEnvironment()
        {
            spaceRoot = new GameObject("HexSpaceEnvironment");
            spaceRoot.transform.SetParent(transform, false);

            // 1. 360-degree Starfield + Nebula + Sun Backdrop Sphere
            Shader spaceShader = Shader.Find("Hegomonya/HexSpaceBackdrop");
            if (spaceShader != null)
            {
                spaceMat = new Material(spaceShader);
                GameObject sky = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sky.name = "SpaceBackdropSphere";
                sky.transform.SetParent(spaceRoot.transform, false);
                sky.transform.localScale = Vector3.one * 220f;
                Collider sc = sky.GetComponent<Collider>();
                if (sc != null) Destroy(sc);
                MeshRenderer smr = sky.GetComponent<MeshRenderer>();
                if (smr != null) smr.sharedMaterial = spaceMat;
            }

            // 2. Static celestial bodies placed around all directions (Moon, Mars, Saturn + Ring, Neptune)
            CreateStaticPlanet("Moon", new Vector3(14f, 6f, 16f), 1.05f, new Color(0.78f, 0.80f, 0.84f));
            CreateStaticPlanet("Mars", new Vector3(-42f, -14f, -38f), 2.2f, new Color(0.76f, 0.34f, 0.22f));
            GameObject saturn = CreateStaticPlanet("Saturn", new Vector3(48f, -22f, -34f), 3.4f, new Color(0.86f, 0.75f, 0.54f));
            if (saturn != null)
            {
                GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                ring.name = "SaturnRing";
                ring.transform.SetParent(saturn.transform, false);
                ring.transform.localScale = new Vector3(2.25f, 0.025f, 2.25f);
                ring.transform.localRotation = Quaternion.Euler(24f, 15f, -18f);
                Collider rc = ring.GetComponent<Collider>();
                if (rc != null) Destroy(rc);
                MeshRenderer rmr = ring.GetComponent<MeshRenderer>();
                if (rmr != null) rmr.material = CreateSimplePlanetMat(new Color(0.78f, 0.70f, 0.56f));
            }
            CreateStaticPlanet("Neptune", new Vector3(-36f, 28f, 44f), 2.5f, new Color(0.24f, 0.48f, 0.86f));
        }

        private GameObject CreateStaticPlanet(string planetName, Vector3 pos, float diameter, Color color)
        {
            GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            obj.name = planetName;
            obj.transform.SetParent(spaceRoot.transform, false);
            obj.transform.localPosition = pos;
            obj.transform.localScale = Vector3.one * diameter;
            Collider c = obj.GetComponent<Collider>();
            if (c != null) Destroy(c);
            MeshRenderer mr = obj.GetComponent<MeshRenderer>();
            if (mr != null) mr.material = CreateSimplePlanetMat(color);
            return obj;
        }

        private static Material CreateSimplePlanetMat(Color color)
        {
            Shader s = Shader.Find("Unlit/Color");
            if (s == null) s = Shader.Find("Standard");
            Material m = new Material(s);
            m.color = color;
            return m;
        }

        private Material BindSharedData(Material m, Vector4 gridParams)
        {
            if (mapLayerSource != null) m.CopyPropertiesFromMaterial(mapLayerSource);
            else Debug.LogWarning("[HexWorld] Dağ ve deniz katman materyali atanmamış.", this);
            m.SetTexture(OwnerTexId, WorldData.OwnerTexture);
            m.SetTexture(RegionTexId, WorldData.RegionTexture);
            m.SetTexture(PaletteTexId, WorldData.PaletteTexture);
            m.SetVector(GridParamsId, gridParams);
            // Legacy atlas: -60..75 latitude; relief has the recorded 9+9 pixel seam crop.
            m.SetVector("_MapLayerUv", new Vector4(6528f / 6510f, (WorldData.LatTop - WorldData.LatBottom) / 135f,
                -9f / 6510f, (WorldData.LatBottom + 60f) / 135f));
            m.SetTexture("_TurkeyOwnerTex", WorldData.TurkeyOwnerTexture);
            m.SetTexture("_TurkeyRegionTex", WorldData.TurkeyRegionTexture);
            m.SetVector("_TurkeyGrid", WorldData.TurkeyGrid);
            m.SetVector("_TurkeyRect", WorldData.TurkeyRect);
            m.SetFloat(SelectedRegionProp, -1f);
            return m;
        }

        private void SetRigVisibility(bool globe, bool flat, bool clouds)
        {
            if (globeRoot != null) globeRoot.SetActive(globe);
            if (spaceRoot != null) spaceRoot.SetActive(globe);
            if (flatRoot != null) flatRoot.SetActive(flat);
            if (cloudOverlay != null) cloudOverlay.SetActive(clouds);
        }

        private void Update()
        {
            if (WorldData == null || !WorldData.IsLoaded || targetCamera == null) return;
            UpdateCloudOverlayScale();

            switch (State)
            {
                case HexWorldViewState.Globe: UpdateGlobeInput(); UpdateGlobeCamera(); break;
                case HexWorldViewState.EnteringMap: UpdateEnteringTransition(); break;
                case HexWorldViewState.FlatMap: if (!gameplayInput) UpdateFlatMapInput(); break;
                case HexWorldViewState.LeavingMap: UpdateLeavingTransition(); break;
            }
        }

        private void UpdateCloudOverlayScale()
        {
            if (cloudOverlay == null || !cloudOverlay.activeSelf || targetCamera == null) return;
            float dist = targetCamera.nearClipPlane + 0.15f;
            cloudOverlay.transform.localPosition = new Vector3(0f, 0f, dist);
            float h = targetCamera.orthographic
                ? targetCamera.orthographicSize * 2.15f
                : 2f * dist * Mathf.Tan(targetCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.15f;
            cloudOverlay.transform.localScale = new Vector3(h * targetCamera.aspect, h, 1f);
        }

        // ── Public API ──────────────────────────────────────────────────────────

        public void EnterFlatMapAt(float latDeg, float lonDeg, int regionId = -1)
        {
            if (State != HexWorldViewState.Globe || WorldData.IsInsidePolarCap(latDeg, lonDeg)) return;
            ResetInput();
            pendingRegionId = regionId;
            transStartLat = currentLat; transStartLon = currentLon; transStartDist = currentGlobeDistance;
            transTargetLat = Mathf.Clamp(latDeg, WorldData.LatBottom + 1f, WorldData.LatTop - 1f);
            transTargetLon = WrapLon(lonDeg);
            float cosLat = Mathf.Clamp(Mathf.Cos(transTargetLat * Mathf.Deg2Rad), 0.35f, 1f);
            transTargetOrtho = Mathf.Clamp(flatEntryOrthoSize * (0.75f + 0.25f * cosLat), FlatMinSize, FlatMaxSize * 0.8f);
            BeginTransition(HexWorldViewState.EnteringMap);
        }

        public void LeaveFlatMapToGlobe()
        {
            if (State != HexWorldViewState.FlatMap || targetCamera == null) return;
            ResetInput();
            World2DToLatLon(targetCamera.transform.position, out transTargetLat, out transTargetLon);
            transTargetLat = Mathf.Clamp(transTargetLat, WorldData.LatBottom + 2f, WorldData.LatTop - 2f);
            transTargetLon = WrapLon(transTargetLon);
            BeginTransition(HexWorldViewState.LeavingMap);
        }

        public void ConquerRegion(int regionId, byte newOwnerIdx) => WorldData?.SetRegionOwner(regionId, newOwnerIdx);

        public void SelectRegion(int regionId, bool notify = true)
        {
            SelectedRegionId = regionId;
            if (globeMat != null) globeMat.SetFloat(SelectedRegionProp, regionId);
            if (flatMat != null) flatMat.SetFloat(SelectedRegionProp, regionId);
            if (notify && regionId >= 0 && WorldData != null && regionId < WorldData.Regions.Length)
                OnRegionSelected?.Invoke(regionId, WorldData.Regions[regionId]);
        }

        public void SyncGameplayPresentation()
        {
            if (globeMat != null && flatMat != null) globeMat.CopyPropertiesFromMaterial(flatMat);
        }

        private void BeginTransition(HexWorldViewState next)
        {
            transTimer = 0f;
            viewSwapped = false;
            if (cloudOverlay != null) cloudOverlay.SetActive(true);
            if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 0f);
            SetState(next);
        }

        private void SetState(HexWorldViewState next)
        {
            if (State == next) return;
            State = next;
            OnViewStateChanged?.Invoke(State);
        }

        // ── Transitions ─────────────────────────────────────────────────────────

        private void UpdateEnteringTransition()
        {
            transTimer += Time.deltaTime;
            float tSwap = approachDuration + cloudCoverDuration;
            float tTotal = tSwap + cloudRevealDuration;

            if (transTimer < approachDuration)
            {
                float p = Smooth(transTimer / approachDuration);
                currentLat = Mathf.Lerp(transStartLat, transTargetLat, p);
                currentLon = WrapLon(transStartLon + WrapLon(transTargetLon - transStartLon) * p);
                currentGlobeDistance = Mathf.Lerp(transStartDist, globeApproachDistance, p);
                UpdateGlobeCamera();
                if (globeMat != null) globeMat.SetFloat(RegionBorderAlphaProp, Mathf.Lerp(0.5f, 0.95f, p));
            }
            else if (transTimer < tSwap)
            {
                float p = Smooth((transTimer - approachDuration) / cloudCoverDuration);
                currentLat = transTargetLat; currentLon = transTargetLon;
                currentGlobeDistance = Mathf.Lerp(globeApproachDistance, globeApproachDistance * 0.92f, p);
                UpdateGlobeCamera();
                if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, p);
            }
            else
            {
                if (!viewSwapped)
                {
                    if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 1f);
                    SetRigVisibility(globe: false, flat: true, clouds: true);
                    targetCamera.orthographic = true;
                    targetCamera.orthographicSize = transTargetOrtho;
                    Vector3 pos2D = LatLonToWorld2D(transTargetLat, transTargetLon);
                    targetCamera.transform.SetPositionAndRotation(new Vector3(pos2D.x, pos2D.y, -10f), Quaternion.identity);
                    if (pendingRegionId >= 0) SelectRegion(pendingRegionId);
                    viewSwapped = true;
                }

                float p = Smooth((transTimer - tSwap) / cloudRevealDuration);
                if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 1f - p);
                targetCamera.orthographicSize = Mathf.Lerp(transTargetOrtho * 1.12f, transTargetOrtho, p);
                if (transTimer >= tTotal)
                {
                    if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 0f);
                    if (cloudOverlay != null) cloudOverlay.SetActive(false);
                    SetState(HexWorldViewState.FlatMap);
                }
            }
        }

        private void UpdateLeavingTransition()
        {
            transTimer += Time.deltaTime;
            float tTotal = cloudCoverDuration + cloudRevealDuration;

            if (transTimer < cloudCoverDuration)
            {
                float p = Smooth(transTimer / cloudCoverDuration);
                if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, p);
                targetCamera.orthographicSize = Mathf.Lerp(FlatReturnSize, FlatMaxSize * 1.15f, p);
            }
            else
            {
                if (!viewSwapped)
                {
                    if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 1f);
                    SetRigVisibility(globe: true, flat: false, clouds: true);
                    currentLat = transTargetLat; currentLon = transTargetLon;
                    currentGlobeDistance = globeApproachDistance;
                    targetCamera.orthographic = false;
                    targetCamera.fieldOfView = globeFov;
                    UpdateGlobeCamera();
                    viewSwapped = true;
                }

                float p = Smooth((transTimer - cloudCoverDuration) / cloudRevealDuration);
                if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 1f - p);
                currentGlobeDistance = Mathf.Lerp(globeApproachDistance, globeDefaultDistance * 0.85f, p);
                UpdateGlobeCamera();
                if (transTimer >= tTotal)
                {
                    if (cloudMat != null) cloudMat.SetFloat(CloudCoverageProp, 0f);
                    if (cloudOverlay != null) cloudOverlay.SetActive(false);
                    SetState(HexWorldViewState.Globe);
                }
            }
        }

        // ── Input & Camera ──────────────────────────────────────────────────────

        private void UpdateGlobeCamera()
        {
            if (targetCamera == null) return;
            float latR = currentLat * Mathf.Deg2Rad, lonR = currentLon * Mathf.Deg2Rad;
            Vector3 dir = new Vector3(Mathf.Cos(latR) * Mathf.Sin(lonR), Mathf.Sin(latR), -Mathf.Cos(latR) * Mathf.Cos(lonR));
            targetCamera.transform.position = dir * (currentGlobeDistance * GlobeScale);
            targetCamera.transform.LookAt(Vector3.zero, Vector3.up);
            if (globeMat != null)
                globeMat.SetFloat(RegionBorderAlphaProp, Mathf.Lerp(0.25f, 0.90f, Mathf.InverseLerp(globeMaxDistance, globeMinDistance, currentGlobeDistance)));
        }

        private bool TryReadPinchDelta(out float delta)
        {
            delta = 0f;
            if (Input.touchCount != 2) { pinchActive = false; return false; }
            float dist = Vector2.Distance(Input.GetTouch(0).position, Input.GetTouch(1).position);
            if (!pinchActive) { pinchActive = true; isDragging = false; lastPinchDist = dist; return true; }
            delta = dist - lastPinchDist;
            lastPinchDist = dist;
            return true;
        }

        private void UpdateGlobeInput()
        {
            if (IsPointerOverUI()) return;
            if (TryReadPinchDelta(out float pinchDelta))
            {
                currentGlobeDistance = Mathf.Clamp(currentGlobeDistance - pinchDelta * 0.015f, globeMinDistance, globeMaxDistance);
                return;
            }
            if (Mathf.Abs(Input.mouseScrollDelta.y) > 0.001f)
                currentGlobeDistance = Mathf.Clamp(currentGlobeDistance - Input.mouseScrollDelta.y * 1.1f, globeMinDistance, globeMaxDistance);

            if (Input.GetMouseButtonDown(0))
            {
                isDragging = true; pointerDownPos = lastPointerPos = Input.mousePosition;
                pointerDownTime = Time.unscaledTime; globeVelLat = globeVelLon = 0f;
            }
            else if (Input.GetMouseButton(0) && isDragging)
            {
                Vector2 cur = Input.mousePosition; Vector2 d = cur - lastPointerPos; lastPointerPos = cur;
                float scale = Mathf.Lerp(0.45f, 1.0f, Mathf.InverseLerp(globeMinDistance, globeMaxDistance, currentGlobeDistance));
                float dLon = -d.x * globeDragSensitivity * scale, dLat = -d.y * globeDragSensitivity * scale;
                currentLon = WrapLon(currentLon + dLon);
                currentLat = Mathf.Clamp(currentLat + dLat, WorldData.LatBottom, WorldData.LatTop);
                float dt = Mathf.Max(0.008f, Time.deltaTime);
                globeVelLon = dLon / dt; globeVelLat = dLat / dt;
            }
            else if (Input.GetMouseButtonUp(0) && isDragging)
            {
                isDragging = false;
                if (IsTap(Input.mousePosition)) HandleGlobeTap(Input.mousePosition);
            }
            else if (Mathf.Abs(globeVelLon) > 0.01f || Mathf.Abs(globeVelLat) > 0.01f)
            {
                currentLon = WrapLon(currentLon + globeVelLon * Time.deltaTime);
                currentLat = Mathf.Clamp(currentLat + globeVelLat * Time.deltaTime, WorldData.LatBottom, WorldData.LatTop);
                float damp = Mathf.Exp(-6.5f * Time.deltaTime);
                globeVelLon *= damp; globeVelLat *= damp;
            }
        }

        private void HandleGlobeTap(Vector2 screenPos)
        {
            if (globeRoot == null || !Physics.Raycast(targetCamera.ScreenPointToRay(screenPos), out RaycastHit hit, 100f)) return;
            if (hit.transform != globeRoot.transform) return;

            Vector3 localDir = globeRoot.transform.InverseTransformPoint(hit.point).normalized;
            float latDeg = Mathf.Asin(Mathf.Clamp(localDir.y, -1f, 1f)) * Mathf.Rad2Deg;
            float lonDeg = Mathf.Atan2(localDir.x, -localDir.z) * Mathf.Rad2Deg;
            int regionId = WorldData.LatLonToRegionId(latDeg, lonDeg);
            if (regionId < 0) return;

            SelectRegion(regionId);
            EnterFlatMapAt(latDeg, lonDeg, regionId);
        }

        private void UpdateFlatMapInput()
        {
            if (IsPointerOverUI()) return;
            if (TryReadPinchDelta(out float pinchDelta)) { ApplyFlatZoom(-pinchDelta * 0.008f); return; }
            if (Mathf.Abs(Input.mouseScrollDelta.y) > 0.001f) ApplyFlatZoom(-Input.mouseScrollDelta.y * 0.45f);

            if (Input.GetMouseButtonDown(0))
            {
                isDragging = true; pointerDownPos = lastPointerPos = Input.mousePosition;
                pointerDownTime = Time.unscaledTime;
            }
            else if (Input.GetMouseButton(0) && isDragging)
            {
                Vector3 prevW = targetCamera.ScreenToWorldPoint(new Vector3(lastPointerPos.x, lastPointerPos.y, 10f));
                Vector3 curW = targetCamera.ScreenToWorldPoint(new Vector3(Input.mousePosition.x, Input.mousePosition.y, 10f));
                lastPointerPos = Input.mousePosition;

                Vector3 pos = targetCamera.transform.position + (prevW - curW);
                float halfW = FlatWidth * 0.5f;
                if (pos.x > halfW) pos.x -= FlatWidth;
                else if (pos.x < -halfW) pos.x += FlatWidth;
                float maxY = Mathf.Max(0f, flatMapHeight * 0.5f - targetCamera.orthographicSize * 0.65f);
                targetCamera.transform.position = new Vector3(pos.x, Mathf.Clamp(pos.y, -maxY, maxY), -10f);
            }
            else if (Input.GetMouseButtonUp(0) && isDragging)
            {
                isDragging = false;
                if (IsTap(Input.mousePosition))
                {
                    Vector3 wp = targetCamera.ScreenToWorldPoint(new Vector3(Input.mousePosition.x, Input.mousePosition.y, 10f));
                    float u = Mathf.Repeat((wp.x / FlatWidth) + 0.5f, 1f);
                    float v = (wp.y / flatMapHeight) + 0.5f;
                    if (v >= 0f && v <= 1f) SelectRegion(WorldData.UvToRegionId(u, v));
                }
            }
        }

        private void ApplyFlatZoom(float delta)
        {
            float next = Mathf.Clamp(targetCamera.orthographicSize + delta, FlatMinSize, FlatMaxSize);
            targetCamera.orthographicSize = next;
            if (delta > 0f && next >= FlatReturnSize) LeaveFlatMapToGlobe();
        }

        public Vector3 LatLonToWorld2D(float latDeg, float lonDeg)
        {
            WorldData.LatLonToUv(latDeg, lonDeg, out float u, out float v);
            return new Vector3((u - 0.5f) * FlatWidth, (v - 0.5f) * flatMapHeight, 0f);
        }

        public void World2DToLatLon(Vector3 worldPos, out float latDeg, out float lonDeg)
        {
            float u = Mathf.Repeat((worldPos.x / FlatWidth) + 0.5f, 1f);
            float v = Mathf.Clamp01((worldPos.y / flatMapHeight) + 0.5f);
            WorldData.UvToLatLon(u, v, out latDeg, out lonDeg);
        }

        private bool IsTap(Vector2 upPos) => Vector2.Distance(upPos, pointerDownPos) <= 16f && (Time.unscaledTime - pointerDownTime) <= 0.35f;
        private static float WrapLon(float lon) { lon = (lon + 180f) % 360f; return (lon < 0f ? lon + 360f : lon) - 180f; }
        private static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        private static bool IsPointerOverUI()
        {
            if (EventSystem.current == null) return false;
            return Input.touchCount > 0
                ? EventSystem.current.IsPointerOverGameObject(Input.GetTouch(0).fingerId)
                : EventSystem.current.IsPointerOverGameObject();
        }
    }
}
