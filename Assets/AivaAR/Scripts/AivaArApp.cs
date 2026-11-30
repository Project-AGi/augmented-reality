using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.InputSystem.XR;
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

        private InputAction _positionAction;
        private InputAction _rotationAction;
        private ARRaycastManager _raycastManager;
        private ARPlaneManager _planeManager;
        private ARAnchorManager _anchorManager;
        private ARAnchor _anchor;
        private Material _floorIndicatorMaterial;
        private LineRenderer _placementIndicator;
        private readonly Dictionary<ARPlane, LineRenderer> _floorOutlines = new();
        private bool _placing;
        private GameObject _avatarRoot;
        private AivaActionController _actions;
        private string _avatarError;
        private AivaVrmLoader _loader;
        private AivaReplyStream _replies;
        private VRMBlendShapeProxy _face;
        private TouchScreenKeyboard _addressKeyboard;
        private string _telepathyAddress = "";
        private float _talkUntil;
        private float _mouthWeight;
        private string _status = "Move the phone slowly so ARCore can find the floor.";

        // Scale UI by screen height so buttons and text stay readable on
        // high-resolution phone screens (e.g. 2400 px tall → ~2.2x).
        private float UiScale => Mathf.Max(1f, Screen.height / 1080f);
        private float ActionButtonHeight => 96f * UiScale;
        private float ConnectionPanelHeight => 200f * UiScale;

        private void Awake()
        {
            EnhancedTouchSupport.Enable();
            CreateArRig();
            _avatarRoot = new GameObject("AIVA Avatar");
            _actions = _avatarRoot.AddComponent<AivaActionController>();
            _avatarRoot.SetActive(false);
            _replies = gameObject.AddComponent<AivaReplyStream>();
            _replies.TextArrived += AnimateReply;
            _replies.ReplyInterrupted += StopReplyAnimation;

            _loader = gameObject.AddComponent<AivaVrmLoader>();
            _loader.Loaded += model =>
            {
                _actions.Bind(model);
                _face = model.GetComponent<VRMBlendShapeProxy>();
                _avatarError = null;
            };
            _loader.Failed += error => { _avatarError = error; _status = error; };
            _loader.LoadInto(_avatarRoot.transform);
        }

        private void CreateArRig()
        {
            var sessionObject = new GameObject("AR Session");
            sessionObject.AddComponent<ARSession>();
            sessionObject.AddComponent<ARInputManager>();

            var originObject = new GameObject("XR Origin");
            originObject.SetActive(false);
            var origin = originObject.AddComponent<XROrigin>();
            _raycastManager = originObject.AddComponent<ARRaycastManager>();
            _planeManager = originObject.AddComponent<ARPlaneManager>();
            _planeManager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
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
            var poseDriver = cameraObject.AddComponent<TrackedPoseDriver>();
            _positionAction = new InputAction("AR camera position", InputActionType.Value, "<HandheldARInputDevice>/devicePosition");
            _rotationAction = new InputAction("AR camera rotation", InputActionType.Value, "<HandheldARInputDevice>/deviceRotation");
            _positionAction.Enable();
            _rotationAction.Enable();
            poseDriver.positionInput = new InputActionProperty(_positionAction);
            poseDriver.rotationInput = new InputActionProperty(_rotationAction);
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

            UpdateMouth();
            UpdateFloorIndicators();
            UpdatePlaneStatus();
            if (_anchor != null && !_planeManager.enabled && !_placing)
                _status = ARSession.state == ARSessionState.SessionTracking && _anchor.trackingState == TrackingState.Tracking
                    ? "AIVA placed. Move slowly to keep tracking stable."
                    : "Tracking is limited. Move slowly and point at textured surroundings.";

            if (_addressKeyboard != null) return;
            if (Touch.activeTouches.Count == 0 || Touch.activeTouches[0].phase != TouchPhase.Began) return;
            var touch = Touch.activeTouches[0];
            if (touch.screenPosition.y < ActionButtonHeight + 20f
                || touch.screenPosition.y > Screen.height - ConnectionPanelHeight) return;
            PlaceAt(touch.screenPosition);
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
                pose = hit.pose;
                return true;
            }
            return false;
        }

        private void UpdateFloorIndicators()
        {
            if (_placementIndicator == null) return;
            var scanning = _planeManager != null && _planeManager.enabled;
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
            if (_avatarError != null) { _status = _avatarError; return; }
            if (_planeManager == null || !_planeManager.enabled || _placing) return;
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
            if (_placementIndicator != null) Destroy(_placementIndicator.gameObject);
            if (_floorIndicatorMaterial != null) Destroy(_floorIndicatorMaterial);
            _positionAction?.Dispose();
            _rotationAction?.Dispose();
            if (EnhancedTouchSupport.enabled) EnhancedTouchSupport.Disable();
        }

        private async void PlaceAt(Vector2 screenPoint)
        {
            if (_placing || _anchorManager.subsystem?.running != true) return;
            if (!TryFloorHit(screenPoint, out var pose))
            {
                _status = "No floor found there. Move the phone slowly and try again.";
                return;
            }

            var camera = Camera.main;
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
                var result = await _anchorManager.TryAddAnchorAsync(pose);
                if (this == null) return;
                if (!result.status.IsSuccess() || result.value == null)
                {
                    _status = "Could not anchor AIVA. Tap a detected floor point again.";
                    return;
                }

                var previous = _anchor;
                _anchor = result.value;
                _avatarRoot.transform.SetParent(_anchor.transform, false);
                _avatarRoot.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                _avatarRoot.SetActive(true);
                if (previous != null && !_anchorManager.TryRemoveAnchor(previous))
                    Destroy(previous.gameObject);
                _status = "AIVA is anchored here for this AR session.";
                _planeManager.enabled = false;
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

            DrawReplyControls(style, buttonStyle);

            var buttonWidth = (Screen.width - 48) / 3f;
            var buttonHeight = ActionButtonHeight;
            var y = Screen.height - buttonHeight - 20f;
            if (GUI.Button(new Rect(12, y, buttonWidth, buttonHeight), "Place / Move", buttonStyle))
            {
                _planeManager.enabled = true;
                _planeSearchStarted = 0f;
                _status = "Tap the floor where the chamber should stand.";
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

        private void DrawReplyControls(GUIStyle statusStyle, GUIStyle buttonStyle)
        {
            var width = Screen.width - 32f;
            var y = 20f + 76f * UiScale;
            var height = 32f * UiScale;
            var connectWidth = width * 0.32f;
            var addressRect = new Rect(16, y, width - connectWidth - 8f, height);
            var addressLabel = string.IsNullOrEmpty(_telepathyAddress) ? "Telepathy HTTPS address" : _telepathyAddress;
            var previous = GUI.enabled;
            GUI.enabled = !_replies.Active && _addressKeyboard == null;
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
        }
    }
}

