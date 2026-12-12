namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using UnityEngine;
    using UnityEngine.TextCore.LowLevel;
    using UnityEngine.TextCore.Text;
    using UnityEngine.UIElements;
    using Object = UnityEngine.Object;

    /*
        Panel text settings can be shared with unrelated game UI. Keep the
        fallback chain on this surface and leave the document font intact.
        Dynamic atlases cost memory even for one character, so create them
        only when a symbol or supplementary character reaches the view.
     */
    internal sealed class TerminalGlyphFallback
    {
        private Font _primary;
        private Font _fallback;
        private FontAsset _composite;
        private FontAsset _symbols;
        private VisualElement _scope;
        private string _lastInput;
        private bool _attempted;

        private static bool NeedsFallback(string value)
        {
            for (int i = 0; i < value.Length; ++i)
            {
                char ch = value[i];
                if (0x80 <= ch && (char.IsSurrogatePair(value, i) || char.GetUnicodeCategory(ch) == UnicodeCategory.OtherSymbol))
                {
                    return true;
                }
            }
            return false;
        }

        private static FontAsset Create(Font font, int size, int padding, int atlasSize)
        {
            FontAsset asset = FontAsset.CreateFontAsset(font, size, padding, GlyphRenderMode.SDFAA, atlasSize, atlasSize, AtlasPopulationMode.Dynamic, true);
            if (asset != null)
            {
                asset.hideFlags = HideFlags.DontSave;
                asset.atlasTextures[0].hideFlags = HideFlags.DontSave;
                asset.material.hideFlags = HideFlags.DontSave;
            }
            return asset;
        }

        internal void SetFonts(Font primary, Font fallback)
        {
            if (_primary == primary && _fallback == fallback)
            {
                return;
            }

            VisualElement scope = _scope;
            Clear();
            _primary = primary;
            _fallback = fallback;
            if (scope != null)
            {
                Attach(scope);
            }
        }

        internal void ObserveInput(VisualElement scope, string value)
        {
            if (_attempted || string.Equals(value, _lastInput, StringComparison.Ordinal))
            {
                return;
            }

            _lastInput = value;
            ObserveText(scope, value);
        }

        internal void ObserveText(VisualElement scope, string value)
        {
            if (!_attempted && _fallback != null && !string.IsNullOrEmpty(value) && NeedsFallback(value))
            {
                Attach(scope);
            }
        }

        internal void Clear()
        {
            if (_scope != null && _scope.style.unityFontDefinition.value.fontAsset == _composite)
            {
                _scope.style.unityFontDefinition = StyleKeyword.Null;
            }

            if (_composite != null)
            {
                Object.Destroy(_composite);
            }
            if (_symbols != null)
            {
                Object.Destroy(_symbols);
            }
            _primary = null;
            _fallback = null;
            _composite = null;
            _symbols = null;
            _scope = null;
            _lastInput = null;
            _attempted = false;
        }

        private void Attach(VisualElement scope)
        {
            if (scope == null || _primary == null || _fallback == null || _fallback == _primary)
            {
                return;
            }

            _attempted = true;
            _symbols = Create(_fallback, 48, 5, 512);
            if (_symbols == null)
            {
                return;
            }

            _composite = Create(_primary, 90, 9, 1024);
            if (_composite == null)
            {
                Object.Destroy(_symbols);
                _symbols = null;
                return;
            }

            _composite.fallbackFontAssetTable = new List<FontAsset> { _symbols };
            scope.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromSDFFont(_composite));
            _scope = scope;
        }
    }
}
