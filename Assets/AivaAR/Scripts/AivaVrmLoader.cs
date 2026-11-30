using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UniGLTF;
using UnityEngine;
using UnityEngine.Networking;
using VRM;

namespace Aiva.AivaAR
{
    public sealed class AivaVrmLoader : MonoBehaviour
    {
        private RuntimeGltfInstance _instance;

        public event Action<GameObject> Loaded;
        public event Action<string> Failed;

        public void LoadInto(Transform parent)
        {
            StartCoroutine(DownloadAndLoad(parent));
        }

        private IEnumerator DownloadAndLoad(Transform parent)
        {
            var path = Path.Combine(Application.streamingAssetsPath, "Grace.vrm");
            using var request = UnityWebRequest.Get(path);
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Failed?.Invoke($"Could not load Grace.vrm: {request.error}");
                yield break;
            }

            var task = LoadBytes(parent, request.downloadHandler.data);
            while (!task.IsCompleted)
            {
                yield return null;
            }

            if (task.IsFaulted)
            {
                Failed?.Invoke(task.Exception?.GetBaseException().Message ?? "Unknown VRM loading error");
            }
        }

        private async Task LoadBytes(Transform parent, byte[] bytes)
        {
            var instance = await VrmUtility.LoadBytesAsync(
                "Grace.vrm",
                bytes,
                new RuntimeOnlyAwaitCaller());

            // Loading can finish after the scene or target mount is destroyed.
            if (this == null || parent == null)
            {
                instance.Dispose();
                return;
            }
            _instance?.Dispose();
            _instance = instance;
            _instance.transform.SetParent(parent, false);
            _instance.transform.localPosition = Vector3.zero;
            _instance.transform.localRotation = Quaternion.identity;
            _instance.transform.localScale = Vector3.one;
            _instance.EnableUpdateWhenOffscreen();
            _instance.ShowMeshes();
            // Normalise the imported VRM to a human-sized avatar using its humanoid bones.
            var animator = _instance.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
            {
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                var leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                var rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                if (head != null && (leftFoot != null || rightFoot != null))
                {
                    var foot = leftFoot != null && rightFoot != null
                        ? (leftFoot.position + rightFoot.position) * 0.5f
                        : (leftFoot != null ? leftFoot.position : rightFoot.position);
                    var headToFoot = Vector3.Distance(head.position, foot);
                    if (headToFoot > 0.001f)
                    {
                        _instance.transform.localScale = Vector3.one * (1.48f / headToFoot);
                        foot = leftFoot != null && rightFoot != null
                            ? (leftFoot.position + rightFoot.position) * 0.5f
                            : (leftFoot != null ? leftFoot.position : rightFoot.position);
                        var localFoot = parent.InverseTransformPoint(foot);
                        _instance.transform.localPosition -= new Vector3(0f, localFoot.y, 0f);
                    }
                }
            }
            Loaded?.Invoke(_instance.gameObject);
        }

        private void OnDestroy()
        {
            _instance?.Dispose();
            _instance = null;
        }
    }
}

