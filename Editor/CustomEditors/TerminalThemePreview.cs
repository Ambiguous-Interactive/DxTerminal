#if UNITY_EDITOR
namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
    using System.Collections.Generic;
    using UnityEngine;
    using UnityEngine.UIElements;

    internal sealed class TerminalThemePreview : VisualElement
    {
        private readonly VisualElement _surface = new() { name = "PreviewSurface" };
        private readonly Label _prompt = new("›") { name = "PreviewPrompt" };
        private readonly Label _command = new("spawn goblin 3") { name = "PreviewCommand" };
        private readonly Label _message = new("Spawned 3 goblins");
        private readonly Label _warning = new("▲ Path blocked");
        private readonly Label _error = new("■ Missing target") { name = "PreviewError" };

        internal TerminalThemePreview()
        {
            name = "RolePreview";
            AddToClassList("dx-theme-preview");
            VisualElement heading = TerminalEditorControls.Row(this);
            Label title = TerminalEditorStyles.Text("Live preview", "dx-heading");
            title.AddToClassList("dx-field");
            heading.Add(title);
            Toggle bright = new() { name = "PreviewBright", text = "Bright scene" };
            heading.Add(bright);

            VisualElement backdrop = new() { name = "PreviewBackdrop" };
            backdrop.AddToClassList("dx-preview-backdrop");
            backdrop.style.backgroundColor = Color.black;
            bright.RegisterValueChangedCallback(evt =>
            {
                backdrop.style.backgroundColor = evt.newValue ? Color.white : Color.black;
            });
            Add(backdrop);
            _surface.AddToClassList("dx-preview-log");
            backdrop.Add(_surface);
            VisualElement echo = new();
            echo.AddToClassList("dx-row");
            echo.Add(_prompt);
            echo.Add(_command);
            _surface.Add(echo);
            _surface.Add(_message);
            _surface.Add(_warning);
            _surface.Add(_error);
        }

        internal void Apply(IReadOnlyDictionary<string, Color> colors)
        {
            _surface.style.backgroundColor = colors["surface"];
            _prompt.style.color = colors["accent"];
            _command.style.color = colors["accent-soft"];
            _message.style.color = colors["ink-body"];
            _warning.style.color = colors["warning"];
            _error.style.color = colors["error-text"];
            _error.style.backgroundColor = colors["surface-raised"];
            _error.style.borderLeftColor = colors["error-line"];
            _error.style.borderLeftWidth = 3f;
        }
    }
}
#endif
