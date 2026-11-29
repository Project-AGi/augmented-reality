#if UNITY_EDITOR
using Aiva.AivaAR;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aiva.AivaAR.Editor
{
    public static class AivaArProjectSetup
    {
        private const string ScenePath = "Assets/AivaAR/AivaAR.unity";

        [MenuItem("AIVA AR/Configure Android and Create Scene")]
        public static void Configure()
        {
            PlayerSettings.companyName = "OppaAI";
            PlayerSettings.productName = "AIVA AR";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "ai.oppa.aiva.ar");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            // ARCore Required + Vulkan requires API 29 or newer.
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            IncludeStandardShader();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var app = new GameObject("AIVA AR App");
            app.AddComponent<AivaArApp>();
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();

            Debug.Log(
                "AIVA AR scene created. In Project Settings > XR Plug-in Management > Android, " +
                "enable ARCore before building to your phone.");
        }

        [MenuItem("AIVA AR/Include Standard Shader")]
        public static void IncludeStandardShader()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset");
            if (assets.Length == 0)
            {
                Debug.LogError("AIVA AR: could not open GraphicsSettings.asset.");
                return;
            }

            var shader = Shader.Find("Standard");
            if (shader == null)
            {
                Debug.LogError("AIVA AR: the Standard shader is not available in this project.");
                return;
            }

            var settings = new SerializedObject(assets[0]);
            var shaders = settings.FindProperty("m_AlwaysIncludedShaders");
            for (var i = 0; i < shaders.arraySize; i++)
            {
                if (shaders.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                {
                    Debug.Log("AIVA AR: the Standard shader is already included in builds.");
                    return;
                }
            }

            shaders.InsertArrayElementAtIndex(shaders.arraySize);
            shaders.GetArrayElementAtIndex(shaders.arraySize - 1).objectReferenceValue = shader;
            settings.ApplyModifiedProperties();
            EditorUtility.SetDirty(assets[0]);
            AssetDatabase.SaveAssets();
            Debug.Log("AIVA AR: added the Standard shader to Always Included Shaders.");
        }
    }
}
#endif

