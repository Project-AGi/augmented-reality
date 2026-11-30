using System.Collections;
using UnityEngine;
using VRM;

namespace Aiva.AivaAR
{
    public sealed class AivaActionController : MonoBehaviour
    {
        private Transform _model;
        private Animator _animator;
        private static readonly BlendShapeKey Blink = BlendShapeKey.CreateFromPreset(BlendShapePreset.Blink);
        private VRMBlendShapeProxy _face;
        private Transform _chest;
        private Transform _head;
        private Quaternion _chestRest;
        private Quaternion _headRest;
        private Quaternion _modelRestRotation;
        private float _nextBlink;
        private float _blinkStarted = -1f;
        private float _nextWave;
        private float _nextGlance;
        private float _glanceTarget;
        private float _glance;
        private Transform _leftUpperArm;
        private Transform _leftLowerArm;
        private Transform _rightHand;
        private Quaternion _leftRest;
        private Quaternion _waveUpper;
        private Transform _rightUpperArm;
        private Transform _rightLowerArm;
        private Quaternion _upperRest;
        private Quaternion _lowerRest;
        private Coroutine _action;
        private Coroutine _walk;
        private Transform _leftThigh, _rightThigh, _leftShin, _rightShin;
        private Quaternion _leftThighRest, _rightThighRest, _leftShinRest, _rightShinRest;

        public void Bind(GameObject model)
        {
            _model = model.transform;
            _modelRestRotation = _model.localRotation;
            _face = model.GetComponent<VRMBlendShapeProxy>();
            _nextBlink = Time.time + Random.Range(2f, 5f);
            _nextWave = Time.time + Random.Range(20f, 35f);
            _nextGlance = Time.time + Random.Range(3f, 6f);
            _animator = model.GetComponent<Animator>();
            if (_animator == null || !_animator.isHuman)
            {
                return;
            }

            _leftThigh = _animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            _rightThigh = _animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            _leftShin = _animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            _rightShin = _animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            if (_leftThigh != null) _leftThighRest = _leftThigh.localRotation;
            if (_rightThigh != null) _rightThighRest = _rightThigh.localRotation;
            if (_leftShin != null) _leftShinRest = _leftShin.localRotation;
            if (_rightShin != null) _rightShinRest = _rightShin.localRotation;
            _chest = _animator.GetBoneTransform(HumanBodyBones.Chest);
            if (_chest == null) _chest = _animator.GetBoneTransform(HumanBodyBones.Spine);
            _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            if (_chest != null) _chestRest = _chest.localRotation;
            if (_head != null) _headRest = _head.localRotation;
            _leftUpperArm = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _leftLowerArm = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            _rightHand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
            _rightUpperArm = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _rightLowerArm = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            // Aim using the imported bone directions, not assumed VRM bone axes.
            if (_leftUpperArm != null && _leftLowerArm != null)
            {
                _leftRest = AimBone(_leftUpperArm, _leftLowerArm, new Vector3(-0.25f, -1f, 0f));
                _leftUpperArm.localRotation = _leftRest;
            }
            if (_rightUpperArm != null && _rightLowerArm != null)
            {
                _upperRest = AimBone(_rightUpperArm, _rightLowerArm, new Vector3(0.25f, -1f, 0f));
                _rightUpperArm.localRotation = _upperRest;
                _waveUpper = AimBone(_rightUpperArm, _rightLowerArm, new Vector3(0.8f, 0.6f, 0f));
            }
            if (_rightLowerArm != null) _lowerRest = _rightLowerArm.localRotation;
        }

        private Quaternion AimBone(Transform bone, Transform child, Vector3 modelDirection)
        {
            var current = bone.localRotation * child.localPosition;
            var desired = bone.parent.InverseTransformDirection(_model.TransformDirection(modelDirection.normalized));
            if (current.sqrMagnitude < 0.000001f || desired.sqrMagnitude < 0.000001f)
                return bone.localRotation;
            return Quaternion.FromToRotation(current, desired) * bone.localRotation;
        }

        private void LateUpdate()
        {
            if (_model == null) return;
            var now = Time.time;
            // Small chest movement suggests breathing without moving the anchored feet.
            if (_chest != null)
                _chest.localRotation = _chestRest * Quaternion.Euler(Mathf.Sin(now * 1.15f) * 1.2f, 0f, 0f);

            if (now >= _nextGlance)
            {
                _glanceTarget = Random.value < 0.45f ? 0f : Random.Range(-12f, 12f);
                _nextGlance = now + Random.Range(3f, 7f);
            }
            _glance = Mathf.MoveTowards(_glance, _glanceTarget, Time.deltaTime * 8f);
            if (_head != null) _head.localRotation = _headRest * Quaternion.Euler(0f, _glance, 0f);

            if (_face != null && _face.isActiveAndEnabled)
            {
                if (_blinkStarted < 0f && now >= _nextBlink) _blinkStarted = now;
                if (_blinkStarted >= 0f)
                {
                    var progress = (now - _blinkStarted) / 0.18f;
                    _face.ImmediatelySetValue(Blink, Mathf.Clamp01(1f - Mathf.Abs(progress * 2f - 1f)));
                    if (progress >= 1f)
                    {
                        _blinkStarted = -1f;
                        _nextBlink = now + Random.Range(2.5f, 6f);
                    }
                }
            }
            if (_action == null && _walk == null && now >= _nextWave)
            {
                _nextWave = now + Random.Range(25f, 45f);
                Wave();
            }
        }

        private void StopAction()
        {
            if (_action != null) StopCoroutine(_action);
            _action = null;
            if (_model != null) _model.localRotation = _modelRestRotation;
            if (_rightUpperArm != null) _rightUpperArm.localRotation = _upperRest;
            if (_rightLowerArm != null) _rightLowerArm.localRotation = _lowerRest;
        }

        public void Wave()
        {
            StopMovement();
            if (_rightUpperArm == null || _rightLowerArm == null) return;
            StopAction();
            _nextWave = Time.time + Random.Range(25f, 45f);
            _action = StartCoroutine(WaveRoutine());
        }

        public void TurnAround()
        {
            StopMovement();
            if (_model == null) return;
            StopAction();
            _nextWave = Time.time + Random.Range(25f, 45f);
            _action = StartCoroutine(TurnRoutine());
        }

        private void OnDisable()
        {
            StopMovement();
            StopAction();
        }

        public void StopMovement()
        {
            if (_walk != null) StopCoroutine(_walk);
            _walk = null;
            if (_leftThigh != null) _leftThigh.localRotation = _leftThighRest;
            if (_rightThigh != null) _rightThigh.localRotation = _rightThighRest;
            if (_leftShin != null) _leftShin.localRotation = _leftShinRest;
            if (_rightShin != null) _rightShin.localRotation = _rightShinRest;
        }

        public void WalkTo(Vector3 destination)
        {
            if (_model == null || !isActiveAndEnabled) return;
            StopMovement();
            StopAction();
            _walk = StartCoroutine(WalkRoutine(destination));
        }

        private IEnumerator WalkRoutine(Vector3 destination)
        {
            var phase = 0f;
            while (Vector3.Distance(transform.position, destination) > 0.02f)
            {
                var direction = destination - transform.position;
                direction.y = 0f;
                if (direction.sqrMagnitude > 0.0001f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation,
                        Quaternion.LookRotation(direction, Vector3.up), 180f * Time.deltaTime);
                transform.position = Vector3.MoveTowards(transform.position, destination, 0.35f * Time.deltaTime);
                phase += Time.deltaTime * 7f;
                var swing = Mathf.Sin(phase) * 18f;
                // Rotate about the avatar's sideways axis, allowing different imported bone axes.
                PoseLeg(_leftThigh, _leftThighRest, swing);
                PoseLeg(_rightThigh, _rightThighRest, -swing);
                PoseLeg(_leftShin, _leftShinRest, -Mathf.Max(0f, Mathf.Sin(phase)) * 24f);
                PoseLeg(_rightShin, _rightShinRest, -Mathf.Max(0f, -Mathf.Sin(phase)) * 24f);
                yield return null;
            }
            transform.position = destination;
            _walk = null;
            StopMovement();
        }

        private void PoseLeg(Transform bone, Quaternion rest, float angle)
        {
            if (bone == null) return;
            var axis = bone.parent.InverseTransformDirection(_model.right);
            bone.localRotation = Quaternion.AngleAxis(angle, axis) * rest;
        }

        private IEnumerator WaveRoutine()
        {
            var raisedUpper = _waveUpper;
            yield return RotateBones(_upperRest, raisedUpper, _lowerRest, _lowerRest, 0.45f);
            var raisedLower = _rightHand != null
                ? AimBone(_rightLowerArm, _rightHand, new Vector3(0.2f, 1f, 0f))
                : _lowerRest;
            yield return RotateBones(raisedUpper, raisedUpper, _lowerRest, raisedLower, 0.3f);

            for (var wave = 0; wave < 3; wave++)
            {
                var a = _rightHand != null ? AimBone(_rightLowerArm, _rightHand, new Vector3(-0.15f, 1f, 0f)) : raisedLower;
                var b = _rightHand != null ? AimBone(_rightLowerArm, _rightHand, new Vector3(0.5f, 1f, 0f)) : raisedLower;
                yield return RotateBones(raisedUpper, raisedUpper, a, b, 0.18f);
                yield return RotateBones(raisedUpper, raisedUpper, b, a, 0.18f);
            }

            yield return RotateBones(raisedUpper, _upperRest, raisedLower, _lowerRest, 0.45f);
            _action = null;
        }

        private IEnumerator RotateBones(
            Quaternion upperFrom,
            Quaternion upperTo,
            Quaternion lowerFrom,
            Quaternion lowerTo,
            float duration)
        {
            var elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                var t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                _rightUpperArm.localRotation = Quaternion.Slerp(upperFrom, upperTo, t);
                _rightLowerArm.localRotation = Quaternion.Slerp(lowerFrom, lowerTo, t);
                yield return null;
            }
        }

        private IEnumerator TurnRoutine()
        {
            var start = _model.localRotation;
            var elapsed = 0f;
            while (elapsed < 1.4f)
            {
                elapsed += Time.deltaTime;
                var angle = Mathf.Clamp01(elapsed / 1.4f) * 360f;
                _model.localRotation = start * Quaternion.AngleAxis(angle, Vector3.up);
                yield return null;
            }
            _model.localRotation = start;
            _action = null;
        }
    }
}

