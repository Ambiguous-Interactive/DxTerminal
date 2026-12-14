namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using UnityEngine;
    using UnityEngine.TextCore.LowLevel;
    using UnityEngine.TextCore.Text;
    using UnityEngine.UIElements;

    /*
        Keep private font chains off shared PanelTextSettings. TextCore can
        still draw a material after its element has left the tree. Detach
        the style and let Unity unload unused assets instead of destroying
        textures underneath queued draws. Cache only the last few faces.
     */
    internal sealed class TerminalGlyphFallback
    {
        private const int MaxFaces = 4;
        private const HideFlags Temporary = HideFlags.HideAndDontSave & ~HideFlags.DontUnloadUnusedAsset;
        private static readonly List<FontAsset> Faces = new(MaxFaces);

        private Font _primary;
        private Font _fallback;
        private FontAsset _composite;
        private VisualElement _scope;
        private StyleFontDefinition _original;
        private string _lastInput;
        private bool _attempted;
        private bool _enabled;
        private char _lastSymbol;
        private bool _primaryHasSymbol;
#if !UNITY_2022_2_OR_NEWER
        private uint[] _scalar;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetFonts()
        {
            Faces.Clear();
        }

        private static FontAsset Create(Font font, int size, int padding, int atlasSize)
        {
            FontAsset asset = FontAsset.CreateFontAsset(font, size, padding, GlyphRenderMode.SDFAA, atlasSize, atlasSize, AtlasPopulationMode.Dynamic, true);
            if (asset != null)
            {
                asset.hideFlags = Temporary;
                asset.atlasTextures[0].hideFlags = Temporary;
                asset.material.hideFlags = Temporary;
            }
            return asset;
        }

        private static FontAsset Resolve(Font primary, Font fallback)
        {
            FontAsset symbols = null;
            for (int i = Faces.Count - 1; 0 <= i; --i)
            {
                FontAsset face = Faces[i];
                if (face == null || face.fallbackFontAssetTable == null || face.fallbackFontAssetTable.Count == 0 || face.fallbackFontAssetTable[0] == null)
                {
                    Faces.RemoveAt(i);
                    continue;
                }

                FontAsset candidate = face.fallbackFontAssetTable[0];
                if (candidate.sourceFontFile == fallback)
                {
                    symbols = candidate;
                    if (face.sourceFontFile == primary)
                    {
                        return face;
                    }
                }
            }

            if (symbols == null)
            {
                symbols = Create(fallback, 48, 5, 512);
                if (symbols == null)
                {
                    return null;
                }
            }

            FontAsset composite = Create(primary, 90, 9, 1024);
            if (composite != null)
            {
                composite.fallbackFontAssetTable = new List<FontAsset> { symbols };
                if (Faces.Count == MaxFaces)
                {
                    Faces.RemoveAt(0);
                }
                Faces.Add(composite);
            }
            return composite;
        }

        internal bool SetFonts(Font primary, Font fallback)
        {
            if (_primary == primary && _fallback == fallback)
            {
                return false;
            }

            bool wasEnabled = _enabled;
            Clear();
            _primary = primary;
            _fallback = fallback;
            _enabled = primary != null && fallback != null && fallback != primary;
            return wasEnabled || _enabled;
        }

        internal void ObserveInput(VisualElement scope, string value)
        {
            if (!_enabled || (ReferenceEquals(scope, _scope) || !_attempted) && string.Equals(value, _lastInput, StringComparison.Ordinal))
            {
                return;
            }
            _lastInput = value;
            ObserveText(scope, value);
        }

        internal bool ObserveText(VisualElement scope, string value)
        {
            if (!_enabled || scope == null || string.IsNullOrEmpty(value))
            {
                return false;
            }

            bool found = false;
            for (int i = 0; i < value.Length; ++i)
            {
                char ch = value[i];
                if (ch < 0x80)
                {
                    continue;
                }
                bool pair = char.IsSurrogatePair(value, i);
                if (!pair && (char.GetUnicodeCategory(ch) != UnicodeCategory.OtherSymbol || PrimaryHasSymbol(ch)))
                {
                    continue;
                }

                if (!_attempted || (_composite != null && !ReferenceEquals(_scope, scope)))
                {
                    Attach(scope);
                }
                if (_composite == null)
                {
                    return false;
                }

                uint codePoint = pair ? (uint)char.ConvertToUtf32(value, i) : ch;
                if (pair)
                {
                    ++i;
                }
                // Warm the complete Unicode scalar before UI Toolkit schedules the text job.
                FontAsset symbols = _composite.fallbackFontAssetTable[0];
#if UNITY_2022_2_OR_NEWER
                found |= symbols.HasCharacter(codePoint, searchFallbacks: false, tryAddCharacter: true);
#else
                if (!symbols.HasCharacter((int)codePoint))
                {
                    _scalar ??= new uint[1];
                    _scalar[0] = codePoint;
                    symbols.TryAddCharacters(_scalar);
                }
                found |= symbols.HasCharacter((int)codePoint);
#endif
            }
            return found;
        }

        internal void Clear()
        {
            Detach();
            _primary = null;
            _fallback = null;
            _composite = null;
            _lastInput = null;
            _lastSymbol = default;
            _primaryHasSymbol = false;
            _attempted = false;
            _enabled = false;
        }

        private bool PrimaryHasSymbol(char symbol)
        {
            if (symbol == _lastSymbol)
            {
                return _primaryHasSymbol;
            }

            _lastSymbol = symbol;
            _primaryHasSymbol = false;
            if (_primary != null && _primary.HasCharacter(symbol))
            {
                /*
                    Font.HasCharacter can include a system fallback. Only skip
                    the assigned face if the selected font owns the glyph.
                 */
                _primaryHasSymbol =
                    !_primary.dynamic || (FontEngine.LoadFontFace(_primary) == FontEngineError.Success && FontEngine.TryGetGlyphIndex(symbol, out uint index) && 0 < index);
            }

            return _primaryHasSymbol;
        }

        private void Detach()
        {
            if (_scope != null && _scope.style.unityFontDefinition.value.fontAsset == _composite)
            {
                _scope.style.unityFontDefinition = _original;
            }
            _scope = null;
            _original = default;
        }

        private void Attach(VisualElement scope)
        {
            if (scope == null || _primary == null || _fallback == null || _fallback == _primary)
            {
                return;
            }

            _attempted = true;
            if (_composite == null)
            {
                _composite = Resolve(_primary, _fallback);
            }
            if (_composite != null)
            {
                Detach();
                _original = scope.style.unityFontDefinition;
                scope.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromSDFFont(_composite));
                _scope = scope;
            }
        }
    }
}
