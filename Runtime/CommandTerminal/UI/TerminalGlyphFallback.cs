namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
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
        private bool _attached;
        private uint _lastSymbol;
        private bool _needsFallback;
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

        private static bool HasGlyph(Font font, uint symbol)
        {
            if (font == null)
            {
                return false;
            }

            // Check the font's own texture. Font.HasCharacter can include a system fallback.
            if (!font.dynamic)
            {
                return symbol <= char.MaxValue && font.GetCharacterInfo((char)symbol, out _);
            }
            return FontEngine.LoadFontFace(font) == FontEngineError.Success && FontEngine.TryGetGlyphIndex(symbol, out uint index) && 0 < index;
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
            if (!_enabled || ReferenceEquals(scope, _scope) && string.Equals(value, _lastInput, StringComparison.Ordinal))
            {
                return;
            }
            ObserveText(scope, value);
            _lastInput = value;
        }

        internal bool ObserveText(VisualElement scope, string value)
        {
            if (!_enabled || scope == null)
            {
                return false;
            }

            if (!ReferenceEquals(scope, _scope))
            {
                Detach();
                _scope = scope;
                _lastInput = null;
            }
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            bool found = false;
            for (int i = 0; i < value.Length; ++i)
            {
                char ch = value[i];
                bool pair = char.IsSurrogatePair(value, i);
                if (!pair && !char.IsSymbol(ch))
                {
                    continue;
                }
                uint codePoint = pair ? (uint)char.ConvertToUtf32(value, i) : ch;
                if (pair)
                {
                    ++i;
                }
                if (!NeedsFallback(codePoint))
                {
                    continue;
                }
                if (!_attempted)
                {
                    _attempted = true;
                    _composite = Resolve(_primary, _fallback);
                }
                if (_composite == null)
                {
                    return false;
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

            // Leave the panel's own fallback chain in place until a glyph is ready.
            if (found && !_attached)
            {
                _original = scope.style.unityFontDefinition;
                scope.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromSDFFont(_composite));
                _attached = true;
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
            _needsFallback = false;
            _attempted = false;
            _enabled = false;
        }

        private bool NeedsFallback(uint symbol)
        {
            if (symbol != _lastSymbol)
            {
                _lastSymbol = symbol;
                _needsFallback = !HasGlyph(_primary, symbol) && HasGlyph(_fallback, symbol);
            }

            return _needsFallback;
        }

        private void Detach()
        {
            if (_attached && _scope != null && _scope.style.unityFontDefinition.value.fontAsset == _composite)
            {
                _scope.style.unityFontDefinition = _original;
            }
            _scope = null;
            _original = default;
            _attached = false;
        }
    }
}
