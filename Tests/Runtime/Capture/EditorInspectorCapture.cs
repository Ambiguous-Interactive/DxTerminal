namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;
#if UNITY_EDITOR
    using UnityEditor.UIElements;
#endif

    public static class EditorInspectorCapture
    {
        public static bool IsSupported
        {
            get
            {
#if UNITY_EDITOR
                return TerminalSurfaceCapture.IsSupported;
#else
                return false;
#endif
            }
        }

        public static string UnsupportedReason
        {
            get { return "Inspector capture requires an editor with a graphics device."; }
        }

        /*
            Keep the real inspector and its bindings alive through readback.
            A separate document covers the closed terminal without inheriting
            its zero-height container. No desktop pixels enter the capture.
         */
        public sealed class InspectorScope : IDisposable
        {
            public VisualElement Content { get; private set; }
#if UNITY_EDITOR
            private readonly GameObject _host;
            private readonly UnityEditor.Editor _editor;
#endif

            public InspectorScope(Object target, PanelSettings panel)
            {
#if UNITY_EDITOR
                _host = new GameObject("T4Inspector");
                try
                {
                    _host.SetActive(false);
                    UIDocument document = _host.AddComponent<UIDocument>();
                    document.panelSettings = panel;
                    document.sortingOrder = 1000;
                    _host.SetActive(true);
                    _editor = UnityEditor.Editor.CreateEditor(target);
                    Content = _editor.CreateInspectorGUI();
                    if (Content == null)
                    {
                        throw new InvalidOperationException($"No UI Toolkit Inspector for {target.GetType().Name}.");
                    }
                    Content.style.flexShrink = 0;
                    Content.style.flexGrow = 1;
                    document.rootVisualElement.Add(Content);
                    Content.Bind(_editor.serializedObject);
                }
                catch
                {
                    Dispose();
                    throw;
                }
#endif
            }

            public void Dispose()
            {
#if UNITY_EDITOR
                Content?.Unbind();
                Content?.RemoveFromHierarchy();
                Content = null;
                if (_editor != null)
                {
                    Object.DestroyImmediate(_editor);
                }
                if (_host != null)
                {
                    Object.Destroy(_host);
                }
#endif
            }
        }
    }
}
