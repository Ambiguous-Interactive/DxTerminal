namespace WallstopStudios.DxCommandTerminal.Themes
{
    using System.Collections.Generic;
    using UnityEngine;

    [CreateAssetMenu(menuName = "Wallstop Studios/DxTerminal/Font Pack", fileName = nameof(TerminalFontPack), order = 1_111_123)]
    public class TerminalFontPack : ScriptableObject
    {
        public virtual IReadOnlyList<Font> Fonts
        {
            get { return _fonts; }
        }

        [SerializeField]
        protected internal List<Font> _fonts = new();
    }
}
