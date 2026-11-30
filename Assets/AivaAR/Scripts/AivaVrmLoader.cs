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
            // Measure the imported geometry once; do not depend on Animator initialisation
            // while its parent is hidden. The height slider scales this 1.65 m baseline.
            var minY = float.PositiveInfinity;
            var maxY = float.NegativeInfinity;
            // Shared mesh vertices are bind-space data. Bake the current skin pose
            // before measuring, so bone transforms are included in the height.
            var baked = new Mesh();
            try
            {
                foreach (var renderer in _instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (renderer.sharedMesh == null) continue;
                    renderer.BakeMesh(baked, false);
                    foreach (var vertex in baked.vertices)
                    {
                        var local = _instance.transform.InverseTransformPoint(renderer.transform.TransformPoint(vertex));
                        minY = Mathf.Min(minY, local.y);
                        maxY = Mathf.Max(maxY, local.y);
                    }
                    baked.Clear();
                }
            }
            finally { Destroy(baked); }
            var height = maxY - minY;
            if (height > 0.01f && !float.IsInfinity(height))
            {
                var scale = 1.65f / height;
                _instance.transform.localScale = Vector3.one * scale;
                _instance.transform.localPosition = Vector3.up * (-minY * scale);
                Debug.Log($"AIVA AR: source height {height:F3} m; fixed avatar height 1.65 m; scale {scale:F3}.");
            }
            else
            {
                Failed?.Invoke("Could not measure the VRM mesh height.");
                return;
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

