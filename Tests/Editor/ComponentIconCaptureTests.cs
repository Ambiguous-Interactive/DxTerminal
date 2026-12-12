#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Tests.Editor
{
    using System;
    using System.IO;
    using NUnit.Framework;
    using UI;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.Rendering;
    using Object = UnityEngine.Object;

    public sealed class ComponentIconCaptureTests
    {
        private static void Write(Texture icon, string name)
        {
            if (icon == null)
            {
                TestContext.Out.WriteLine($"No texture for {name}.");
                return;
            }

            TestContext.Out.WriteLine($"{name} {icon.name} {icon.width} x {icon.height} from {AssetDatabase.GetAssetPath(icon)}");
            string directory = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Packages/com.wallstop-studios.dxcommandterminal/.artifacts/t4/icons");
            Directory.CreateDirectory(directory);
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(icon.width, icon.height, 0, RenderTextureFormat.ARGB32);
            Texture2D sample = new(icon.width, icon.height, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(icon, target);
                RenderTexture.active = target;
                sample.ReadPixels(new Rect(0, 0, icon.width, icon.height), 0, 0);
                sample.Apply();
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), sample.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(sample);
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [TestCase(typeof(TerminalUI))]
        [TestCase(typeof(CommandPaletteUI))]
        public void CaptureAddComponentAndInspectorTextures(Type type)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Editor icon capture needs a graphics device.");
            }

            GameObject owner = new("Icons");
            try
            {
                owner.SetActive(false);
                MonoBehaviour behaviour = (MonoBehaviour)owner.AddComponent(type);
                MonoScript script = MonoScript.FromMonoBehaviour(behaviour);
                Write(AssetPreview.GetMiniThumbnail(script), type.Name + "-menu");
                Write(EditorGUIUtility.ObjectContent(behaviour, type).image, type.Name + "-inspector");
                Write(AssetPreview.GetMiniThumbnail(behaviour), type.Name + "-preview");
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }
    }
}
#endif
