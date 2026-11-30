using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Unity.XR.CoreUtils;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;
using VRM;

namespace Aiva.AivaAR
{
    public sealed class AivaArApp : MonoBehaviour
    {
        private static readonly List<ARRaycastHit> Hits = new();
        private static readonly BlendShapeKey Mouth = BlendShapeKey.CreateFromPreset(BlendShapePreset.A);

        private InputAction _cameraPosition;
        private InputAction _cameraRotation;
        private float _nextPoseLog;
        private Vector3 _lastLoggedAnchor;
        private bool _hasLoggedAnchor;
        private ARSession _session;
        private float _stableSince = -1f;
        private string _lastTrackingState;
        private ARRaycastManager _raycastManager;
        private ARPlaneManager _planeManager;
        private ARAnchorManager _anchorManager;
        private ARAnchor _anchor;
        private Material _floorIndicatorMaterial;
        private LineRenderer _placementIndicator;
        private readonly Dictionary<ARPlane, LineRenderer> _floorOutlines = new();
        private bool _placing;
        private bool _selecting = true;
        private bool _driving;
        private Vector2 _driveInput;
        private ARPlane _placedPlane;
        private float _avatarHeight = 1.7f;
        private float FooterHeight => ActionButtonHeight + 204f * UiScale + 20f;
        private bool RawTracking => ARSession.state == ARSessionState.SessionTracking &&
            ARSession.notTrackingReason == NotTrackingReason.None &&
            (_anchor == null || _anchor.trackingState == TrackingState.Tracking);
        private bool CameraPoseReady => _cameraPosition != null && _cameraPosition.controls.Count > 0 &&
            _cameraRotation != null && _cameraRotation.controls.Count > 0;
        private bool TrackingReady => CameraPoseReady && RawTracking && _stableSince >= 0f && Time.unscaledTime - _stableSince >= 2f;
        private string TrackingMessage => !CameraPoseReady
            ? "Waiting for AR camera position input…"
            : !RawTracking
            ? $"Tracking: {ARSession.notTrackingReason} ({ARSession.state}). Scan textured surroundings slowly."
            : "Stabilising tracking... hold the phone steady for 2 seconds.";

        private bool _cubeMode = true;
        private GameObject _testCube;
        private Material _cubeMaterial;
        private GameObject _loadedModel;
        private bool _vrmLoading;
        private GameObject _avatarRoot;
        private AivaActionController _actions;
        private string _avatarError;
        private bool _avatarReady;
        private AivaVrmLoader _loader;
        private AivaReplyStream _replies;
        private VRMBlendShapeProxy _face;
        private TouchScreenKeyboard _addressKeyboard;
        private TouchScreenKeyboard _chatKeyboard;
        private string _chatDraft = "";
        private Vector2 _replyScroll;
        private string _displayedReply;
        private string _telepathyAddress = "https://aiva.ide-chroma.ts.net";
        private float _talkUntil;
        private float _mouthWeight;
        private string _status = "Move the phone slowly so ARCore can find the floor.";

        // Scale UI by screen height so buttons and text stay readable on
        // high-resolution phone screens (e.g. 2400 px tall → ~2.2x).
        private float UiScale => Mathf.Max(1f, Screen.height / 1080f);
        private float ActionButtonHeight => 96f * UiScale;
        private float ConnectionPanelHeight => (_cubeMode ? 200f : 350f) * UiScale;

        private void Awake()
        {
            EnhancedTouchSupport.Enable();
            CreateArRig();
            _avatarRoot = new GameObject("AIVA Avatar");
            _actions = _avatarRoot.AddComponent<AivaActionController>();
            _actions.enabled = false;
            _testCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _testCube.name = "20 cm tracking test cube";
            _testCube.transform.SetParent(_avatarRoot.transform, false);
            _testCube.transform.localPosition = Vector3.up * 0.1f;
            _testCube.transform.localScale = Vector3.one * 0.2f;
            Destroy(_testCube.GetComponent<BoxCollider>());
            var cubeShader = Shader.Find("Legacy Shaders/Diffuse") ?? Shader.Find("Sprites/Default");
            if (cubeShader != null)
            {
                _cubeMaterial = new Material(cubeShader) { color = new Color(0.15f, 0.7f, 1f, 1f) };
                _testCube.GetComponent<Renderer>().sharedMaterial = _cubeMaterial;
            }
            _avatarReady = true;
            _avatarRoot.SetActive(false);
            _replies = gameObject.AddComponent<AivaReplyStream>();
            _replies.TextArrived += AnimateReply;
            _replies.ReplyInterrupted += StopReplyAnimation;

            _loader = gameObject.AddComponent<AivaVrmLoader>();
            _loader.Loaded += model =>
            {
                _loadedModel = model;
                _actions.Bind(model);
                model.SetActive(!_cubeMode);
                _avatarReady = true;
                _vrmLoading = false;
                _face = model.GetComponent<VRMBlendShapeProxy>();
                _avatarError = null;
            };
            _loader.Failed += error => { _vrmLoading = false; _avatarError = error; _status = error; };
            // Cube baseline starts without loading a VRM or connecting to chat.
        }

        private void CreateArRig()
        {
            var sessionObject = new GameObject("AR Session");
            _session = sessionObject.AddComponent<ARSession>();
            _session.requestedTrackingMode = TrackingMode.PositionAndRotation;
            sessionObject.AddComponent<ARInputManager>();

            var originObject = new GameObject("XR Origin");
            originObject.SetActive(false);
            var origin = originObject.AddComponent<XROrigin>();
            origin.CameraYOffset = 0f;
            _raycastManager = originObject.AddComponent<ARRaycastManager>();
            _planeManager = originObject.AddComponent<ARPlaneManager>();
            _planeManager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
            _planeManager.enabled = !_cubeMode;
            _anchorManager = originObject.AddComponent<ARAnchorManager>();

            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(originObject.transform, false);
            var cameraObject = new GameObject("AR Camera");
            cameraObject.transform.SetParent(offset.transform, false);
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            cameraObject.AddComponent<AudioListener>();
            // Use the Input System ARCore layout registered by the ARCore package.
            var driver = cameraObject.AddComponent<TrackedPoseDriver>();
            _cameraPosition = new InputAction("AR camera position", InputActionType.Value,
                "<HandheldARInputDevice>/devicePosition", expectedControlType: "Vector3");
            _cameraRotation = new InputAction("AR camera rotation", InputActionType.Value,
                "<HandheldARInputDevice>/deviceRotation", expectedControlType: "Quaternion");
            driver.positionInput = new InputActionProperty(_cameraPosition);
            driver.rotationInput = new InputActionProperty(_cameraRotation);
            driver.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
            _cameraPosition.Enable();
            _cameraRotation.Enable();
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 30f;
            cameraObject.AddComponent<ARCameraManager>();
            cameraObject.AddComponent<ARCameraBackground>();
            origin.CameraFloorOffsetObject = offset;
            origin.Camera = camera;
            originObject.SetActive(true);

            var lightObject = new GameObject("Avatar light");
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            lightObject.transform.rotation = Quaternion.Euler(45f, -30f, 0f);

            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
            if (shader != null)
            {
                _floorIndicatorMaterial = new Material(shader);
                _placementIndicator = CreateIndicatorLine("Placement target", null, 0.015f);
                _placementIndicator.loop = true;
                _placementIndicator.positionCount = 48;
                _placementIndicator.gameObject.SetActive(false);
            }
        }

        private float _planeSearchStarted;

        private void Update()
        {
            if (_addressKeyboard != null && _addressKeyboard.status != TouchScreenKeyboard.Status.Visible)
            {
                if (_addressKeyboard.status == TouchScreenKeyboard.Status.Done)
                    _telepathyAddress = _addressKeyboard.text;
                _addressKeyboard = null;
            }

            if (_chatKeyboard != null)
            {
                if (_chatKeyboard.status != TouchScreenKeyboard.Status.Canceled) _chatDraft = _chatKeyboard.text;
                if (_chatKeyboard.status != TouchScreenKeyboard.Status.Visible) _chatKeyboard = null;
            }
            if (!RawTracking) _stableSince = -1f;
            else if (_stableSince < 0f) _stableSince = Time.unscaledTime;
            var trackingState = $"{ARSession.state}/{ARSession.notTrackingReason}/{(_anchor != null ? _anchor.trackingState.ToString() : "unplaced")}";
            if (trackingState != _lastTrackingState)
            {
                Debug.Log($"AIVA AR tracking: {trackingState}; avatar height {_avatarHeight:F2} m.");
                _lastTrackingState = trackingState;
            }
            LogTrackingPose();
            UpdateDrive();
            UpdateMouth();
            UpdateFloorIndicators();
            UpdatePlaneStatus();
            if (_anchor != null && !_selecting && !_placing)
            {
                var tracked = TrackingReady && _anchor.trackingState == TrackingState.Tracking;
                _avatarRoot.SetActive(tracked && (_cubeMode || _loadedModel != null));
                _status = !tracked ? TrackingMessage
                    : _cubeMode ? "Cube anchored in space. Move around it slowly."
                    : _driving ? "Driving: release the arrows to stop."
                    : $"Placed: {_avatarHeight:0.00} m tall. Use Place / Move to reposition.";
            }

            if (_addressKeyboard != null || _chatKeyboard != null) return;
            if (Touch.activeTouches.Count == 0 || Touch.activeTouches[0].phase != TouchPhase.Began) return;
            var touch = Touch.activeTouches[0];
            if (touch.screenPosition.y < FooterHeight
                || touch.screenPosition.y > Screen.height - ConnectionPanelHeight) return;
            if (_selecting) PlaceAt(touch.screenPosition);
        }

        private void LogTrackingPose()
        {
            if (Time.unscaledTime < _nextPoseLog) return;
            _nextPoseLog = Time.unscaledTime + 2f;
            var camera = Camera.main;
            if (camera == null) return;
            var bound = _cameraPosition != null && _cameraPosition.controls.Count > 0 &&
                _cameraRotation != null && _cameraRotation.controls.Count > 0;
            if (_selecting && !bound) _status = "AR camera input unavailable. Reset AR and try again.";
            var anchor = _anchor != null ? _anchor.transform.localPosition : Vector3.zero;
            var delta = _hasLoggedAnchor && _anchor != null ? Vector3.Distance(anchor, _lastLoggedAnchor) : 0f;
            Debug.Log($"AIVA AR pose: bound={bound}, camera={camera.transform.localPosition:F3}, anchorLocal={anchor:F3}, anchorDelta2s={delta:F3}m, scale={_avatarRoot.transform.lossyScale:F3}, session={ARSession.state}, reason={ARSession.notTrackingReason}.");
            _lastLoggedAnchor = anchor;
            _hasLoggedAnchor = _anchor != null;
        }

        private LineRenderer CreateIndicatorLine(string name, Transform parent, float width)
        {
            var indicator = new GameObject(name);
            if (parent != null) indicator.transform.SetParent(parent, false);
            var line = indicator.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.sharedMaterial = _floorIndicatorMaterial;
            line.startColor = line.endColor = new Color(0.15f, 1f, 0.8f, 1f);
            line.startWidth = line.endWidth = width;
            line.numCapVertices = 4;
            return line;
        }

        private bool TryFloorHit(Vector2 screenPoint, out Pose pose)
        {
            pose = default;
            if (!_raycastManager.Raycast(screenPoint, Hits, TrackableType.PlaneWithinPolygon)) return false;
            foreach (var hit in Hits)
            {
                var plane = _planeManager.GetPlane(hit.trackableId);
                if (plane == null || plane.trackingState != TrackingState.Tracking ||
                    plane.alignment != PlaneAlignment.HorizontalUp) continue;
                // A floor candidate must be below the camera and within a usable placement distance.
                var camera = Camera.main;
                if (camera == null) continue;
                var drop = camera.transform.position.y - hit.pose.position.y;
                var distance = Vector3.Distance(camera.transform.position, hit.pose.position);
                if (drop < 0.35f || drop > 2.5f || distance > 5f) continue;
                pose = hit.pose;
                return true;
            }
            return false;
        }

        private void UpdateFloorIndicators()
        {
            if (_placementIndicator == null) return;
            var scanning = !_cubeMode && _planeManager != null && (_selecting || _driving) && TrackingReady;
            foreach (var entry in _floorOutlines.ToArray())
            {
                if (entry.Key == null || entry.Value == null)
                {
                    _floorOutlines.Remove(entry.Key);
                    continue;
                }
                entry.Value.gameObject.SetActive(false);
            }

            if (scanning)
            {
                foreach (var plane in _planeManager.trackables)
                {
                    if (plane.trackingState != TrackingState.Tracking ||
                        plane.alignment != PlaneAlignment.HorizontalUp || plane.boundary.Length < 3) continue;
                    if (!_floorOutlines.TryGetValue(plane, out var line) || line == null)
                    {
                        line = CreateIndicatorLine("Detected floor outline", plane.transform, 0.008f);
                        line.loop = true;
                        _floorOutlines[plane] = line;
                    }
                    var boundary = plane.boundary;
                    line.positionCount = boundary.Length;
                    for (var i = 0; i < boundary.Length; i++)
                        line.SetPosition(i, new Vector3(boundary[i].x, 0.01f, boundary[i].y));
                    line.gameObject.SetActive(true);
                }
            }

            var center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            if (!scanning || _placing || !TryFloorHit(center, out var pose))
            {
                _placementIndicator.gameObject.SetActive(false);
                return;
            }

            _placementIndicator.transform.SetPositionAndRotation(pose.position + Vector3.up * 0.015f, Quaternion.identity);
            for (var i = 0; i < _placementIndicator.positionCount; i++)
            {
                var angle = 2f * Mathf.PI * i / _placementIndicator.positionCount;
                _placementIndicator.SetPosition(i, new Vector3(Mathf.Cos(angle) * 0.18f, 0f, Mathf.Sin(angle) * 0.18f));
            }
            _placementIndicator.gameObject.SetActive(true);
        }

        private void UpdatePlaneStatus()
        {
            if (!_cubeMode && _avatarError != null) { _status = _avatarError; return; }
            if (_planeManager == null || !_selecting || _placing) return;
            if (!TrackingReady) { _status = TrackingMessage; return; }
            if (_cubeMode)
            {
                _status = "Cube test: tap anywhere to place 1.5 m away. No floor needed.";
                return;
            }
            if (_placementIndicator != null && _placementIndicator.gameObject.activeSelf)
            {
                _status = "Floor found. Tap inside the outline to place AIVA.";
                return;
            }
            if (_planeSearchStarted == 0f) _planeSearchStarted = Time.time;
            var elapsed = Time.time - _planeSearchStarted;
            _status = elapsed < 15f
                ? "Scanning... slowly point the center of your screen at the floor."
                : "No floor at the center. Try a well-lit, textured floor and move slowly.";
        }

        private void AnimateReply() => _talkUntil = Time.unscaledTime + 0.28f;

        private void StopReplyAnimation() => _talkUntil = 0f;

        private void UpdateMouth()
        {
            if (_face == null || !_face.isActiveAndEnabled) return;
            var time = Time.unscaledTime;
            // Reply events carry text, so this is a visual cue for reply activity.
            var target = time < _talkUntil ? 0.35f + 0.28f * Mathf.Sin(time * 32f) : 0f;
            var weight = Mathf.MoveTowards(_mouthWeight, target, 7f * Time.unscaledDeltaTime);
            if (weight == _mouthWeight) return;
            _mouthWeight = weight;
            _face.ImmediatelySetValue(Mouth, weight);
        }

        private void OnDestroy()
        {
            if (_replies != null)
            {
                _replies.TextArrived -= AnimateReply;
                _replies.ReplyInterrupted -= StopReplyAnimation;
            }
            _cameraPosition?.Dispose();
            _cameraRotation?.Dispose();
            if (_avatarRoot != null) Destroy(_avatarRoot);
            if (_cubeMaterial != null) Destroy(_cubeMaterial);
            if (_placementIndicator != null) Destroy(_placementIndicator.gameObject);
            if (_floorIndicatorMaterial != null) Destroy(_floorIndicatorMaterial);
            if (EnhancedTouchSupport.enabled) EnhancedTouchSupport.Disable();
        }

        private async void PlaceAt(Vector2 screenPoint)
        {
            if ((!_cubeMode && !_avatarReady) || !_selecting || _placing || !TrackingReady || (!_cubeMode && _avatarError != null) || _anchorManager.subsystem?.running != true) return;
            var camera = Camera.main;
            if (camera == null) return;
            Pose pose;
            ARPlane plane = null;
            if (_cubeMode)
            {
                var ray = camera.ScreenPointToRay(screenPoint);
                // Position is captured once and anchored in world space, not parented to the camera.
                pose = new Pose(ray.GetPoint(1.5f), Quaternion.identity);
            }
            else
            {
                if (!TryFloorHit(screenPoint, out pose))
                {
                    _status = "No floor found there. Move the phone slowly and try again.";
                    return;
                }
                plane = _planeManager.GetPlane(Hits.Find(hit => hit.pose.position == pose.position).trackableId);
                if (plane == null) return;
            }
            var towardCamera = camera == null ? Vector3.forward : camera.transform.position - pose.position;
            towardCamera.y = 0f;
            if (towardCamera.sqrMagnitude > 0.001f)
            {
                pose.rotation = Quaternion.LookRotation(towardCamera.normalized, Vector3.up);
            }

            _placing = true;
            _status = "Anchoring AIVA…";
            try
            {
                var newAnchor = plane != null && _anchorManager.subsystem.subsystemDescriptor.supportsTrackableAttachments
                    ? _anchorManager.AttachAnchor(plane, pose) : null;
                if (newAnchor == null)
                {
                    var result = await _anchorManager.TryAddAnchorAsync(pose);
                    if (this == null) return;
                    if (result.status.IsSuccess()) newAnchor = result.value;
                }
                if (newAnchor == null)
                {
                    _status = "Could not anchor AIVA. Tap a detected floor point again.";
                    return;
                }

                var previous = _anchor;
                _anchor = newAnchor;
                _hasLoggedAnchor = false;
                _placedPlane = plane;
                _selecting = false;
                _driving = false;
                _actions.StopMovement();
                _avatarRoot.transform.SetParent(_anchor.transform, false);
                _avatarRoot.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                _avatarRoot.transform.localScale = Vector3.one * (_cubeMode ? 1f : _avatarHeight / 1.65f);
                Debug.Log($"AIVA AR placed: anchor={_anchor.transform.position}, camera={Camera.main.transform.position}, avatarScale={_avatarRoot.transform.lossyScale}, height={_avatarHeight:F2} m.");
                _avatarRoot.SetActive(true);
                if (previous != null && !_anchorManager.TryRemoveAnchor(previous))
                    Destroy(previous.gameObject);
                _status = "AIVA is anchored here for this AR session.";
                // Keep updating the plane so surface-attached anchors can refine their pose.
                _planeSearchStarted = 0f;
            }
            catch (System.Exception error)
            {
                if (this != null)
                {
                    _status = "Could not anchor AIVA. Tap a detected floor point again.";
                    Debug.LogWarning($"AIVA AR anchor placement failed: {error.Message}");
                }
            }
            finally
            {
                _placing = false;
            }
        }

        private void ResetTracking()
        {
            if (_placing) return;
            _actions.StopMovement();
            _avatarRoot.SetActive(false);
            // Detach before the session destroys its old anchors and trackables.
            _avatarRoot.transform.SetParent(null, true);
            _anchor = null;
            _placedPlane = null;
            _selecting = true;
            _driving = false;
            _stableSince = -1f;
            _planeSearchStarted = 0f;
            _session.Reset();
            _status = "AR reset. Slowly scan the floor and nearby textured objects.";
        }

        private Rect DrivePadRect
        {
            get
            {
                var size = 144f * UiScale;
                return new Rect(Screen.width - size - 16f,
                    Screen.height - ActionButtonHeight - 28f - size, size, size);
            }
        }

        private void UpdateDrive()
        {
            _driveInput = Vector2.zero;
            if (!_cubeMode && _addressKeyboard == null && _chatKeyboard == null && !_selecting && !_placing && _avatarReady && TrackingReady && _anchor != null)
            {
                var pad = DrivePadRect;
                foreach (var touch in Touch.activeTouches)
                {
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled) continue;
                    var point = new Vector2(touch.screenPosition.x, Screen.height - touch.screenPosition.y);
                    if (pad.Contains(point)) { ReadDriveCell(point, pad); break; }
                }
                if (Mouse.current != null && Mouse.current.leftButton.isPressed)
                {
                    var mouse = Mouse.current.position.ReadValue();
                    var point = new Vector2(mouse.x, Screen.height - mouse.y);
                    if (pad.Contains(point)) ReadDriveCell(point, pad);
                }
            }
            if (_driveInput == Vector2.zero)
            {
                if (_driving) _actions.StopMovement();
                _driving = false;
                return;
            }
            _driving = true;
            _actions.DriveStep(_driveInput.y, _driveInput.x, CanDriveTo);
        }

        private void ReadDriveCell(Vector2 point, Rect pad)
        {
            var column = Mathf.Clamp((int)((point.x - pad.x) / (pad.width / 3f)), 0, 2);
            var row = Mathf.Clamp((int)((point.y - pad.y) / (pad.height / 3f)), 0, 2);
            _driveInput = new Vector2(column - 1, 1 - row);
        }

        private bool CanDriveTo(Vector3 destination)
        {
            if (_placedPlane == null) return false;
            var floor = _placedPlane;
            while (floor.subsumedBy != null) floor = floor.subsumedBy;
            if (floor.trackingState != TrackingState.Tracking) return false;
            var point = floor.transform.InverseTransformPoint(destination);
            return InsideSurface(floor, new Vector2(point.x, point.z));
        }

        private void DrawDrivePad(GUIStyle buttonStyle)
        {
            var pad = DrivePadRect;
            var cell = pad.width / 3f;
            var labels = new[] { "↖", "↑", "↗", "←", "STOP", "→", "↙", "↓", "↘" };
            var style = new GUIStyle(buttonStyle) { fontSize = Mathf.RoundToInt(26f * UiScale) };
            var previous = GUI.color;
            for (var row = 0; row < 3; row++)
            for (var column = 0; column < 3; column++)
            {
                var active = _driving && _driveInput == new Vector2(column - 1, 1 - row);
                GUI.color = active ? new Color(0.3f, 1f, 0.8f) : previous;
                if (row == 1 && column == 1) style.fontSize = Mathf.RoundToInt(13f * UiScale);
                else style.fontSize = Mathf.RoundToInt(26f * UiScale);
                GUI.Box(new Rect(pad.x + column * cell, pad.y + row * cell, cell - 3f, cell - 3f), labels[row * 3 + column], style);
            }
            GUI.color = previous;
        }

        private static bool InsideSurface(ARPlane plane, Vector2 point)
        {
            var polygon = plane.boundary;
            var inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                var a = polygon[i]; var b = polygon[j];
                if ((a.y > point.y) != (b.y > point.y) &&
                    point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private void OnGUI()
        {
            var scale = UiScale;
            var style = new GUIStyle(GUI.skin.box)
            {
                fontSize = Mathf.RoundToInt(24f * scale),
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true,
                padding = new RectOffset(18, 18, 12, 12)
            };
            var buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = Mathf.RoundToInt(22f * scale),
                alignment = TextAnchor.MiddleCenter
            };
            GUI.Box(new Rect(16, 16, Screen.width - 32, 76 * scale), _status, style);

            if (_cubeMode)
            {
                DrawCubeControls(style, buttonStyle);
                return;
            }
            DrawReplyControls(style, buttonStyle);

            var buttonWidth = (Screen.width - 48) / 3f;
            var buttonHeight = ActionButtonHeight;
            var y = Screen.height - buttonHeight - 20f;
            var toolbarY = DrivePadRect.y - 34f * scale;
            GUI.Label(new Rect(16, toolbarY, 160f * scale, 30f * scale), $"Height {_avatarHeight:0.00} m");
            var heightEnabled = GUI.enabled;
            GUI.enabled = heightEnabled && _selecting && !_placing;
            var chosenHeight = GUI.HorizontalSlider(new Rect(160f * scale, toolbarY + 10f * scale,
                Mathf.Max(80f, Screen.width - 180f * scale), 28f * scale), _avatarHeight, 1.4f, 2.1f);
            GUI.enabled = heightEnabled;
            if (_selecting && !_placing && !Mathf.Approximately(chosenHeight, _avatarHeight))
            {
                _avatarHeight = chosenHeight;
                _avatarRoot.transform.localScale = Vector3.one * (_cubeMode ? 1f : _avatarHeight / 1.65f);
            }
            DrawDrivePad(buttonStyle);
            var leftWidth = Mathf.Max(80f, DrivePadRect.x - 28f);
            if (GUI.Button(new Rect(16, DrivePadRect.y, leftWidth, 44f * scale), "Cube test", buttonStyle) && !_placing)
                SetCubeMode(true);
            var guiEnabled = GUI.enabled;
            GUI.enabled = !_placing;
            if (GUI.Button(new Rect(16, DrivePadRect.y + 88f * scale, leftWidth, 44f * scale), "Reset AR", buttonStyle))
                ResetTracking();
            GUI.enabled = guiEnabled;
            if (GUI.Button(new Rect(12, y, buttonWidth, buttonHeight), "Place / Move", buttonStyle))
            {
                _selecting = true;
                _driving = false;
                _actions.StopMovement();
                _avatarRoot.SetActive(false);
                _planeSearchStarted = 0f;
                _status = "Tap the outlined floor to place AIVA.";
            }
            if (GUI.Button(new Rect(24 + buttonWidth, y, buttonWidth, buttonHeight), "Wave", buttonStyle))
            {
                _actions.Wave();
            }
            if (GUI.Button(new Rect(36 + buttonWidth * 2, y, buttonWidth, buttonHeight), "Turn", buttonStyle))
            {
                _actions.TurnAround();
            }
        }

        private void SetCubeMode(bool cube)
        {
            _actions.StopMovement();
            _driving = false;
            _cubeMode = cube;
            _planeManager.enabled = !cube;
            _actions.enabled = !cube;
            _testCube.SetActive(cube);
            if (_loadedModel != null) _loadedModel.SetActive(!cube);
            _avatarRoot.transform.localScale = Vector3.one * (cube ? 1f : _avatarHeight / 1.65f);
            if (cube) _replies.Disconnect();
            else if (_loadedModel == null && !_vrmLoading)
            {
                _avatarReady = false;
                _avatarError = null;
                _vrmLoading = true;
                _loader.LoadInto(_avatarRoot.transform);
            }
        }

        private void DrawCubeControls(GUIStyle style, GUIStyle buttonStyle)
        {
            var scale = UiScale;
            var distance = _anchor != null && Camera.main != null
                ? Vector3.Distance(Camera.main.transform.position, _anchor.transform.position).ToString("0.00") + " m"
                : "not placed";
            GUI.Box(new Rect(16, 24 + 76f * scale, Screen.width - 32, 92f * scale),
                $"CUBE TEST • fixed 20 × 20 × 20 cm\nDistance: {distance}\nTracking: {ARSession.state} / {ARSession.notTrackingReason}", style);
            var width = (Screen.width - 48f) / 3f;
            var y = Screen.height - ActionButtonHeight - 20f;
            GUI.enabled = !_placing;
            if (GUI.Button(new Rect(12, y, width, ActionButtonHeight), "Place / Move", buttonStyle))
            {
                _selecting = true;
                _avatarRoot.SetActive(false);
                _planeSearchStarted = 0f;
            }
            if (GUI.Button(new Rect(24 + width, y, width, ActionButtonHeight), "Reset AR", buttonStyle)) ResetTracking();
            if (GUI.Button(new Rect(36 + width * 2f, y, width, ActionButtonHeight), "Show Grace", buttonStyle)) SetCubeMode(false);
            GUI.enabled = true;
        }

        private void DrawReplyControls(GUIStyle statusStyle, GUIStyle buttonStyle)
        {
            var width = Screen.width - 32f;
            var y = 20f + 76f * UiScale;
            var height = 32f * UiScale;
            var connectWidth = width * 0.32f;
            var addressRect = new Rect(16, y, width - connectWidth - 8f, height);
            var addressLabel = string.IsNullOrEmpty(_telepathyAddress) ? "Telepathy HTTPS address" : _telepathyAddress;
            var previous = GUI.enabled;
            GUI.enabled = !_replies.Active && _addressKeyboard == null && _chatKeyboard == null;
            if (TouchScreenKeyboard.isSupported)
            {
                if (GUI.Button(addressRect, addressLabel, buttonStyle))
                    _addressKeyboard = TouchScreenKeyboard.Open(_telepathyAddress, TouchScreenKeyboardType.URL);
            }
            else
            {
                _telepathyAddress = GUI.TextField(addressRect, _telepathyAddress, 2048);
            }

            GUI.enabled = previous;
            if (GUI.Button(new Rect(16f + width - connectWidth, y, connectWidth, height),
                _replies.Active ? "Disconnect" : "Connect", buttonStyle))
            {
                if (_replies.Active) _replies.Disconnect();
                else _replies.Connect(_telepathyAddress);
            }
            GUI.Box(new Rect(16, y + height + 4f, width, 32f * UiScale), _replies.Status, statusStyle);

            var replyY = y + height + 40f * UiScale;
            var replyRect = new Rect(16, replyY, width, 126f * UiScale);
            GUI.Box(replyRect, "");
            var textStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.RoundToInt(21f * UiScale), wordWrap = true, richText = false
            };
            var reply = string.IsNullOrEmpty(_replies.ReplyText) ? "Grace is thinking…" : _replies.ReplyText;
            if (_displayedReply != reply) { _displayedReply = reply; _replyScroll.y = float.MaxValue; }
            var contentWidth = width - 44f;
            var contentHeight = textStyle.CalcHeight(new GUIContent(reply), contentWidth);
            _replyScroll = GUI.BeginScrollView(replyRect, _replyScroll,
                new Rect(0, 0, contentWidth, Mathf.Max(contentHeight + 12f, replyRect.height - 1f)));
            GUI.Label(new Rect(8, 4, contentWidth - 8f, contentHeight + 4f), reply, textStyle);
            GUI.EndScrollView();

            var inputY = replyY + replyRect.height + 6f * UiScale;
            var sendWidth = 80f * UiScale;
            var inputRect = new Rect(16, inputY, width - sendWidth - 8f, 42f * UiScale);
            GUI.enabled = previous && !_replies.Sending && _addressKeyboard == null;
            if (TouchScreenKeyboard.isSupported)
            {
                if (GUI.Button(inputRect, string.IsNullOrEmpty(_chatDraft) ? "Type a message…" : _chatDraft, buttonStyle))
                    _chatKeyboard = TouchScreenKeyboard.Open(_chatDraft, TouchScreenKeyboardType.Default,
                        false, true, false, false, "Message Grace", 2000);
            }
            else _chatDraft = GUI.TextField(inputRect, _chatDraft, 2000);
            GUI.enabled = previous && _replies.Connected && !_replies.Sending &&
                _chatKeyboard == null && _addressKeyboard == null && !string.IsNullOrWhiteSpace(_chatDraft);
            if (GUI.Button(new Rect(24 + width - sendWidth, inputY, sendWidth, inputRect.height),
                _replies.Sending ? "Sending" : "Send", buttonStyle))
            {
                var submitted = _chatDraft;
                _replies.SendText(submitted, success => { if (success && _chatDraft == submitted) _chatDraft = ""; });
            }
            GUI.enabled = previous;
        }
    }
}

