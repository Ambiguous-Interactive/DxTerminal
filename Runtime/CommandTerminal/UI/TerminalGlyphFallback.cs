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
        private Binding _input;
        private string _lastInput;
        private bool _attempted;
        private bool _enabled;
        private uint _lastSymbol;
        private bool _needsFallback;
#if !UNITY_2022_2_OR_NEWER
        private uint[] _scalar;
#endif

        internal static bool IsSymbol(string value, int index)
        {
            if (char.IsSymbol(value, index))
            {
                return true;
            }

            // A keycap ends with an enclosing mark. Its base can include the emoji variation selector.
            if (value[index] != '\u20e3' || index == 0)
            {
                return false;
            }
            int start = value[index - 1] == '\ufe0f' ? index - 2 : index - 1;
            if (start < 0)
            {
                return false;
            }
            char key = value[start];
            return key == '#' || key == '*' || ('0' <= key && key <= '9');
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetFonts()
        {
            Faces.Clear();
        }

        private static bool TryCreate(Font font, int size, int padding, int atlasSize, out FontAsset asset)
        {
            asset = FontAsset.CreateFontAsset(font, size, padding, GlyphRenderMode.SDFAA, atlasSize, atlasSize, AtlasPopulationMode.Dynamic, true);
            if (asset != null)
            {
                asset.hideFlags = Temporary;
                asset.atlasTextures[0].hideFlags = Temporary;
                asset.material.hideFlags = Temporary;
            }
            return asset != null;
        }

        private static bool TryResolve(Font primary, Font fallback, out FontAsset composite)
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
                        composite = face;
                        return true;
                    }
                }
            }

            if (symbols == null && !TryCreate(fallback, 48, 5, 512, out symbols))
            {
                composite = null;
                return false;
            }
            if (!TryCreate(primary, 90, 9, 1024, out composite))
            {
                return false;
            }

            composite.fallbackFontAssetTable = new List<FontAsset> { symbols };
            if (Faces.Count == MaxFaces)
            {
                Faces.RemoveAt(0);
            }
            Faces.Add(composite);
            return true;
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

            Clear();
            _primary = primary;
            _fallback = fallback;
            _enabled = primary != null && fallback != null && fallback != primary;
            return true;
        }

        internal bool ObserveInput(VisualElement scope, string value, VisualElement text = null)
        {
            if (!_enabled)
            {
                return false;
            }
            if (!ReferenceEquals(scope, _input.Element) || !string.Equals(value, _lastInput, StringComparison.Ordinal))
            {
                _input.Apply(scope, scope != null && TryGetFont(value, out FontAsset font) ? font : null, text);
                _lastInput = value;
            }
            return _input.Active;
        }

        internal bool TryGetFont(string value, out FontAsset font)
        {
            if (!_enabled || string.IsNullOrEmpty(value))
            {
                font = null;
                return false;
            }

            bool found = false;
            for (int i = 0; i < value.Length; ++i)
            {
                if (!IsSymbol(value, i))
                {
                    continue;
                }
                uint codePoint = value[i];
                if (char.IsSurrogatePair(value, i))
                {
                    codePoint = (uint)char.ConvertToUtf32(value, i);
                    ++i;
                }
                if (!NeedsFallback(codePoint))
                {
                    continue;
                }
                if (!_attempted)
                {
                    _attempted = true;
                    if (!TryResolve(_primary, _fallback, out _composite))
                    {
                        font = null;
                        return false;
                    }
                }
                if (_composite == null)
                {
                    font = null;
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

            font = found ? _composite : null;
            return found;
        }

        internal void Clear()
        {
            _input.Apply(null, null);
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

        // Keep the prompt, each recycled message and its trace independent.
        internal struct Binding
        {
            internal VisualElement Element { get; private set; }

            internal bool Active
            {
                get { return _font != null; }
            }

            private FontAsset _font;
            private StyleFontDefinition _original;
#if UNITY_6000_0_OR_NEWER
            private VisualElement _text;
            private StyleEnum<TextGeneratorType> _generator;
#endif

            internal void Apply(VisualElement element, FontAsset font, VisualElement text = null)
            {
                if (ReferenceEquals(Element, element) && _font == font)
                {
                    return;
                }

                if (_font != null && Element.style.unityFontDefinition.value.fontAsset == _font)
                {
                    Element.style.unityFontDefinition = _original;
                }

#if UNITY_6000_0_OR_NEWER
                if (_text != null)
                {
                    _text.style.unityTextGenerator = _generator;
                    _text = null;
                }
#endif
                Element = element;
                _font = font;
                _original = default;
                if (font != null)
                {
                    _original = element.style.unityFontDefinition;
                    element.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromSDFFont(font));
#if UNITY_6000_0_OR_NEWER
                    // Advanced text skips the private face when the platform lacks this glyph.
                    if (text != null)
                    {
                        _text = text;
                        _generator = text.style.unityTextGenerator;
                        text.style.unityTextGenerator = TextGeneratorType.Standard;
                    }
#endif
                }
            }
        }
    }
}
