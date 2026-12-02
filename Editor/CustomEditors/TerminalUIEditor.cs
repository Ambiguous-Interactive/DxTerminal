namespace WallstopStudios.DxCommandTerminal.Editor.CustomEditors
{
#if UNITY_EDITOR
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using Attributes;
    using Backend;
    using DxCommandTerminal.Helper;
    using Helper;
    using UnityEditor;
    using UnityEngine;
    using UnityEngine.UIElements;
    using Input;
    using Persistence;
    using Themes;
    using UI;
    using Object = UnityEngine.Object;
#if ENABLE_INPUT_SYSTEM
    using UnityEngine.InputSystem;
#endif

    [InitializeOnLoad]
    [CustomEditor(typeof(TerminalUI))]
    public sealed class TerminalUIEditor : Editor
    {
        private const string DefaultThemePackGuid = "6dac1d93083d4776a6e29ebef180573a";

        private static readonly TimeSpan CycleInterval = TimeSpan.FromSeconds(0.75);
        private static readonly string[] TextSizeLabels = { "S 13", "M 15", "L 18" };
        private static readonly string[] MotionPresetLabels = { "None", "Subtle", "Snappy" };
        private static readonly Dictionary<TerminalThemePack, (List<string> Names, string[] Labels)> ThemeDisplayNames = new();
        private static List<TerminalThemePack> _themePackNamesSource;
        private static string[] _themePackNames;
        private static List<TerminalFontPack> _fontPackNamesSource;
        private static string[] _fontPackNames;

        private static bool _fontKeyCacheStale = true;
        private static string[] _fontKeyCache = Array.Empty<string>();
        private static string[] _fontKeyLabels = Array.Empty<string>();
        private static bool _secondFontKeyCacheStale = true;
        private static string[] _secondFontKeyCache = Array.Empty<string>();
        private static string[] _secondFontKeyLabels = Array.Empty<string>();

        private int _commandIndex;
        private string[] _ignorableCommandLabels = Array.Empty<string>();
        private TerminalUI _lastSeen;

        private readonly HashSet<string> _allCommands = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _defaultCommands = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _nonDefaultCommands = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _seenCommands = new(StringComparer.OrdinalIgnoreCase);
        private readonly SortedSet<string> _intermediateResults = new(StringComparer.OrdinalIgnoreCase);
        private readonly SortedDictionary<string, SortedDictionary<string, Font>> _fontsByPrefix = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<TerminalLogType, int> _seenLogTypes = new();
        private readonly List<TerminalFontPack> _fontPacks = new();
        private readonly List<TerminalThemePack> _themePacks = new();

        /*
            OnGUI redraws every frame, so the popup option arrays and font-key
            arrays are cached and rebuilt only when their source changes
            (reference + count stamps). Static because the derived data is a
            pure function of the shared pack lists; every inspector instance
            renders the same options.
         */
        private int? _themeIndex;
        private int? _fontKey;
        private int? _secondFontKey;
        private int? _themePackIndex;
        private int? _fontPackIndex;
        private bool _isCyclingThemes;
        private bool _isCyclingFonts;
        private bool _persistThemeChanges;

        private TimeSpan? _lastFontCycleTime;
        private TimeSpan? _lastThemeCycleTime;

        private readonly Stopwatch _timer = Stopwatch.StartNew();

        private bool _editorUpdateAttached;
        private GUIStyle _impactButtonStyle;
        private GUIStyle _impactLabelStyle;

        static TerminalUIEditor()
        {
            ObjectFactory.componentWasAdded += HandleComponentAdded;
            EditorApplication.projectChanged += ThemeDisplayNames.Clear;
        }

        internal static string[] FriendlyThemeNames(TerminalThemePack pack)
        {
            List<string> names = pack._themeNames;
            if (ThemeDisplayNames.TryGetValue(pack, out (List<string> Names, string[] Labels) entry) && ReferenceEquals(entry.Names, names) && entry.Labels.Length == names.Count)
            {
                return entry.Labels;
            }

            Dictionary<string, double> ratios = ClassicThemeContrast.ReadRatios(pack);
            string[] labels = CreateNames(names, name =>
            {
                string displayName = FriendlyThemeName(name);
                if (ratios.TryGetValue(name, out double ratio))
                {
                    return FormattableString.Invariant($"{displayName} ({ratio:F2}:1 contrast)");
                }

                return displayName;
            });
            ThemeDisplayNames[pack] = (names, labels);
            return labels;
        }

        private static void HandleComponentAdded(Component addedComponent)
        {
            bool anyChange = false;
            if (addedComponent is TerminalUI terminal && terminal != null)
            {
                CheckForUIDocumentProblems(terminal);

                if (terminal._themePack == null)
                {
                    terminal._themePack = AssetDatabase.LoadAssetAtPath<TerminalThemePack>(AssetDatabase.GUIDToAssetPath(DefaultThemePackGuid));
                    if (terminal._themePack == null)
                    {
                        TerminalThemePack[] themePacks = LoadAll<TerminalThemePack>();
                        int themePackIndex = Array.FindIndex(themePacks, static themePack =>
                        {
                            return string.Equals(themePack.name, "Minimal", StringComparison.OrdinalIgnoreCase);
                        });
                        if (themePackIndex < 0)
                        {
                            themePackIndex = themePacks.Length - 1;
                        }

                        if (0 <= themePackIndex)
                        {
                            terminal._themePack = themePacks[themePackIndex];
                        }
                    }

                    _ = TrySetupDefaultTheme(terminal);
                }

                if (terminal._fontPack == null)
                {
                    TerminalFontPack[] fontPacks = LoadAll<TerminalFontPack>();
                    int fontPackIndex = Array.FindIndex(fontPacks, fontPack =>
                    {
                        return string.Equals(fontPack.name, "Minimal", StringComparison.OrdinalIgnoreCase);
                    });
                    if (fontPackIndex < 0)
                    {
                        fontPackIndex = fontPacks.Length - 1;
                    }

                    if (0 <= fontPackIndex && fontPackIndex < fontPacks.Length)
                    {
                        TerminalFontPack fontPack = fontPacks[fontPackIndex];
                        terminal._fontPack = fontPack;
                        _ = TrySetupDefaultFont(terminal);
                    }
                }

                terminal.gameObject.AddComponent<TerminalKeyboardController>();
                terminal.gameObject.AddComponent<TerminalThemePersister>();

                EditorUtility.SetDirty(terminal);
                EditorUtility.SetDirty(terminal.gameObject);
                anyChange = true;
            }
            else
            {
                switch (addedComponent)
                {
                    case TerminalKeyboardController keyboardController when keyboardController != null:
                    {
                        if (keyboardController.TryGetComponent(out terminal))
                        {
                            keyboardController.terminal = terminal;
                            EditorUtility.SetDirty(keyboardController);
                            anyChange = true;
                        }

                        break;
                    }
                    case TerminalThemePersister themePersister when themePersister != null:
                    {
                        if (themePersister.TryGetComponent(out terminal))
                        {
                            themePersister.terminal = terminal;
                            EditorUtility.SetDirty(themePersister);
                            anyChange = true;
                        }

                        break;
                    }
#if ENABLE_INPUT_SYSTEM
                    case PlayerInput playerInput when playerInput != null:
                    {
                        if (playerInput.TryGetComponent(out terminal))
                        {
                            if (!playerInput.TryGetComponent(out TerminalPlayerInputController playerInputController))
                            {
                                playerInputController = playerInput.gameObject.AddComponent<TerminalPlayerInputController>();
                                playerInputController.terminal = terminal;
                                EditorUtility.SetDirty(playerInputController);
                                EditorUtility.SetDirty(playerInput.gameObject);
                                anyChange = true;
                            }

                            if (playerInput.TryGetComponent(out TerminalKeyboardController keyboardController))
                            {
                                keyboardController.enabled = false;
                                EditorUtility.SetDirty(keyboardController);
                                anyChange = true;
                            }
                        }

                        break;
                    }
#endif
                }
            }

            if (anyChange)
            {
                AssetDatabase.SaveAssets();
            }
        }

        private static T[] LoadAll<T>()
            where T : Object
        {
            List<string> directories = new();

            string directory = DirectoryHelper.GetCallerScriptDirectory();
            if (!string.IsNullOrWhiteSpace(directory))
            {
                DirectoryInfo directoryInfo = new(directory);
                if (directoryInfo.Exists)
                {
                    directory = DirectoryHelper.FindPackageRootPath(directory);
                    directory = DirectoryHelper.AbsoluteToUnityRelativePath(directory);
                    directories.Add(directory);
                }
            }

            if (Directory.Exists(Path.Combine(Application.dataPath, "Packages")))
            {
                directories.Add("Packages");
            }

            if (Directory.Exists(Path.Combine(Application.dataPath, "Library")))
            {
                directories.Add("Library");
            }

            directories.Add("Assets");

            HashSet<T> unique = new();
            List<T> ordered = new();
            string[] assetGuids = AssetDatabase.FindAssets($"t:{typeof(T).Name}", directories.ToArray());
            foreach (string guid in assetGuids)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);

                if (string.IsNullOrWhiteSpace(assetPath))
                {
                    continue;
                }

                T item = AssetDatabase.LoadAssetAtPath<T>(assetPath);
                if (item != null && unique.Add(item))
                {
                    ordered.Add(item);
                }
            }
            return ordered.ToArray();
        }

        private static bool CheckForUIDocumentProblems(TerminalUI terminal)
        {
            bool anyChanged = false;
            if (terminal._uiDocument == null)
            {
                terminal._uiDocument = terminal.TryGetComponent(out UIDocument uiDocument) ? uiDocument : terminal.gameObject.AddComponent<UIDocument>();
                anyChanged = true;
            }

            if (terminal._uiDocument.panelSettings != null)
            {
                return anyChanged;
            }

            string[] panelSettingGuids;
            string absoluteStylesPath = DirectoryHelper.FindAbsolutePathToDirectory("Styles");
            if (!string.IsNullOrWhiteSpace(absoluteStylesPath))
            {
                panelSettingGuids = AssetDatabase.FindAssets("t:PanelSettings", new[] { absoluteStylesPath });
                TryFindTerminalSettings();
                if (terminal._uiDocument.panelSettings != null)
                {
                    return true;
                }
            }

            List<string> directories = new();
            if (Directory.Exists(Path.Combine(Application.dataPath, "Library")))
            {
                directories.Add("Library");
            }

            if (Directory.Exists(Path.Combine(Application.dataPath, "Packages")))
            {
                directories.Add("Packages");
            }

            directories.Add("Assets");
            panelSettingGuids = AssetDatabase.FindAssets("t:PanelSettings", directories.ToArray());
            TryFindTerminalSettings();
            return anyChanged;

            void TryFindTerminalSettings()
            {
                foreach (string guid in panelSettingGuids)
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrWhiteSpace(assetPath))
                    {
                        continue;
                    }

                    if (!assetPath.Contains("TerminalSettings", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    PanelSettings panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(assetPath);

                    if (panelSettings == null)
                    {
                        continue;
                    }

                    terminal._uiDocument.panelSettings = panelSettings;
                    anyChanged = true;
                    return;
                }
            }
        }

        private static void RenderCommandManipulationHeader()
        {
            EditorGUILayout.Space();
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Command Manipulation", EditorStyles.boldLabel);
        }

        private static void CollectFonts(TerminalUI terminal, SortedDictionary<string, SortedDictionary<string, Font>> fontsByPrefix)
        {
            if (terminal == null || terminal._fontPack == null || terminal._fontPack._fonts is not { Count: > 0 })
            {
                return;
            }

            if (fontsByPrefix.Count != 0)
            {
                return;
            }

            foreach (Font font in terminal._fontPack._fonts)
            {
                if (font == null)
                {
                    continue;
                }

                string fontName = font.name;
                int indexOfSplit = fontName.IndexOf('-', StringComparison.OrdinalIgnoreCase);
                if (indexOfSplit < 0)
                {
                    indexOfSplit = fontName.IndexOf('_', StringComparison.OrdinalIgnoreCase);
                }

                string key;
                string secondKey;
                if (0 <= indexOfSplit)
                {
                    key = fontName[..indexOfSplit];
                    secondKey = fontName[Mathf.Min(indexOfSplit + 1, fontName.Length)..];
                }
                else
                {
                    key = fontName;
                    secondKey = string.Empty;
                }

                if (!fontsByPrefix.TryGetValue(key, out SortedDictionary<string, Font> fontMapping))
                {
                    fontMapping = new SortedDictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
                    fontsByPrefix[key] = fontMapping;
                }

                fontMapping[secondKey] = font;
            }
        }

        private static bool NamesContain(List<string> names, string candidate)
        {
            foreach (string name in names)
            {
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TrySetupDefaultTheme(TerminalUI terminal)
        {
            if (!string.IsNullOrWhiteSpace(terminal.CurrentTheme) && terminal._themePack != null && NamesContain(terminal._themePack._themeNames, terminal.CurrentTheme))
            {
                return false;
            }

            if (terminal._themePack == null || terminal._themePack._themeNames.Count == 0)
            {
                return false;
            }

            string defaultTheme = FindThemeName(terminal._themePack._themeNames, "Dark", "Light");

            terminal.SetTheme(defaultTheme, persist: true);
            return true;
        }

        private static string FindThemeName(List<string> names, string firstMarker, string secondMarker)
        {
            string name = FindName(names, firstMarker);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = FindName(names, secondMarker);
            }

            if (string.IsNullOrWhiteSpace(name) && 0 < names.Count)
            {
                name = names[0];
            }

            return name;
        }

        private static string FindName(List<string> names, string marker)
        {
            foreach (string name in names)
            {
                if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }

            return null;
        }

        private static string FindFontName(List<Font> fonts, string firstMarker, string secondMarker)
        {
            foreach (Font font in fonts)
            {
                if (font == null)
                {
                    continue;
                }

                string fontName = font.name;
                if (
                    fontName.Contains(firstMarker, StringComparison.OrdinalIgnoreCase)
                    && (secondMarker == null || fontName.Contains(secondMarker, StringComparison.OrdinalIgnoreCase))
                )
                {
                    return fontName;
                }
            }

            return null;
        }

        private static bool TrySetupDefaultFont(TerminalUI terminal)
        {
            if (terminal.CurrentFont != null && terminal._fontPack != null && terminal._fontPack._fonts.Contains(terminal.CurrentFont))
            {
                return false;
            }

            if (terminal._fontPack == null || terminal._fontPack._fonts is not { Count: > 0 })
            {
                return false;
            }

            List<Font> fonts = terminal._fontPack._fonts;
            string defaultFontName = FindFontName(fonts, "SourceCodePro", "Regular");
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Mono", "Regular");
            }
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Mono", null);
            }
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFontName = FindFontName(fonts, "Regular", null);
            }

            Font defaultFont;
            if (string.IsNullOrWhiteSpace(defaultFontName))
            {
                defaultFont = null;
                foreach (Font font in fonts)
                {
                    if (font != null)
                    {
                        defaultFont = font;
                        break;
                    }
                }
            }
            else
            {
                defaultFont = null;
                foreach (Font font in fonts)
                {
                    if (font != null && string.Equals(font.name, defaultFontName, StringComparison.OrdinalIgnoreCase))
                    {
                        defaultFont = font;
                        break;
                    }
                }
            }

            terminal.SetFont(defaultFont, persist: true);
            return true;
        }

        /*
            One cache builder for every derived name array: rebuilds only when
            the source list changes (reference + count stamps) and otherwise
            hands back the cached array, so OnGUI never allocates per frame.
         */
        private static string[] RefreshCache<T>(List<T> source, Func<T, string> nameOf, ref List<T> cachedSource, ref string[] cached)
        {
            if (cached == null || !ReferenceEquals(cachedSource, source) || cached.Length != source.Count)
            {
                cached = CreateNames(source, nameOf);
                cachedSource = source;
            }

            return cached;
        }

        private static string[] CreateNames<T>(List<T> source, Func<T, string> nameOf)
        {
            string[] names = new string[source.Count];
            int position = 0;
            foreach (T item in source)
            {
                names[position++] = nameOf(item);
            }

            return names;
        }

        private static string[] PackNames(List<TerminalThemePack> themePacks)
        {
            return RefreshCache(
                themePacks,
                static pack =>
                {
                    return LogTextSanitizer.Sanitize(pack.name);
                },
                ref _themePackNamesSource,
                ref _themePackNames
            );
        }

        private static string[] PackNames(List<TerminalFontPack> fontPacks)
        {
            return RefreshCache(
                fontPacks,
                static pack =>
                {
                    return LogTextSanitizer.Sanitize(pack.name);
                },
                ref _fontPackNamesSource,
                ref _fontPackNames
            );
        }

        /*
            Strips the "-theme"/"theme-" markers only when present, so clean
            names never allocate a replacement string, and escapes the result
            for the popup that prints it.
         */
        private static string FriendlyThemeName(string themeName)
        {
            if (themeName.Contains("-theme", StringComparison.OrdinalIgnoreCase) || themeName.Contains("theme-", StringComparison.OrdinalIgnoreCase))
            {
                return LogTextSanitizer.Sanitize(
                    themeName.Replace("-theme", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("theme-", string.Empty, StringComparison.OrdinalIgnoreCase)
                );
            }

            return LogTextSanitizer.Sanitize(themeName);
        }

        /*
            One key-array builder for both popups: `keys` is a live collection
            view, so the caller decides when its contents may have changed
            (force) and otherwise the cache holds on reference + count.
            Rebuilds use ICollection<string>.CopyTo, the bulk operation.

            Two arrays, not one: a key is both the text the popup prints and
            the key the font dictionaries are read by, so the popup gets the
            escaped copy and the lookup keeps the raw one. A same-length
            change of contents is a pre-existing limit of the count stamp,
            and it hits both arrays equally.
         */
        private static string[] RefreshKeyCache(ICollection<string> keys, bool force, ref bool stale, ref string[] cached, ref string[] labels)
        {
            if (!force && !stale && cached.Length == keys.Count)
            {
                return cached;
            }

            string[] rebuilt = new string[keys.Count];
            keys.CopyTo(rebuilt, 0);
            LogTextSanitizer.SanitizeInto(rebuilt, ref labels);
            stale = false;
            return cached = rebuilt;
        }

        public override void OnInspectorGUI()
        {
            if (_impactButtonStyle == null)
            {
                _impactButtonStyle = new GUIStyle(GUI.skin.button) { normal = { textColor = Color.yellow }, fontStyle = FontStyle.Bold };
            }

            if (_impactLabelStyle == null)
            {
                _impactLabelStyle = new GUIStyle(GUI.skin.label) { normal = { textColor = new Color(1f, 0.3f, 0.3f, 1f) }, fontStyle = FontStyle.Bold };
            }

            if (_allCommands.Count == 0 || _defaultCommands.Count == 0)
            {
                RefreshCommandCaches();
            }

            TerminalUI terminal = target as TerminalUI;
            if (terminal == null)
            {
                return;
            }

            serializedObject.Update();
            ResetStateIdempotent(force: false);

            bool anyChanged = false;

            bool uiDocumentChanged = CheckForUIDocumentProblems(terminal);
            anyChanged |= uiDocumentChanged;

            bool themesChanged = CheckForThemingAndFontChanges(terminal);
            anyChanged |= themesChanged;

            RenderCyclingPreviews();

            DrawPropertiesExcluding(
                serializedObject,
                "m_Script",
                nameof(TerminalUI._themePack),
                nameof(TerminalUI._fontPack),
                nameof(TerminalUI._persistedTheme),
                nameof(TerminalUI._persistedTextSize),
                nameof(TerminalUI._persistedMotionPreset),
                nameof(TerminalUI._motionPresetMigrated),
                nameof(TerminalUI._uiDocument)
            );

            bool propertiesDirty = CheckForSimpleProperties(terminal);
            anyChanged |= propertiesDirty;

            RenderCommandManipulationHeader();

            bool ignoredCommandsUpdated = CheckForIgnoredCommandUpdates(terminal);
            anyChanged |= ignoredCommandsUpdated;

            bool commandsUpdated = CheckForDisabledCommandProblems(terminal);
            anyChanged |= commandsUpdated;

            serializedObject.ApplyModifiedProperties();
            if (anyChanged)
            {
                EditorUtility.SetDirty(terminal);
            }
        }

        private string[] FontKeys()
        {
            return RefreshKeyCache(_fontsByPrefix.Keys, force: false, ref _fontKeyCacheStale, ref _fontKeyCache, ref _fontKeyLabels);
        }

        private string[] SecondFontKeys(SortedDictionary<string, Font> availableFonts)
        {
            return RefreshKeyCache(availableFonts.Keys, force: _fontKeyCacheStale, ref _secondFontKeyCacheStale, ref _secondFontKeyCache, ref _secondFontKeyLabels);
        }

        private void OnEnable()
        {
            RefreshCommandCaches();
            _fontsByPrefix.Clear();
            _fontKeyCacheStale = true;
            _secondFontKeyCacheStale = true;

            ResetStateIdempotent(force: true);

            if (!_editorUpdateAttached)
            {
                EditorApplication.update += EditorUpdate;
                _editorUpdateAttached = true;
            }
        }

        private void OnDisable()
        {
            if (_editorUpdateAttached)
            {
                EditorApplication.update -= EditorUpdate;
                _editorUpdateAttached = false;
            }
        }

        private void ResetStateIdempotent(bool force)
        {
            foreach (TerminalThemePack themePack in TerminalAssetPackPostProcessor.NewThemePacks)
            {
                _themePacks.Add(themePack);
            }
            TerminalAssetPackPostProcessor.NewThemePacks.Clear();
            foreach (TerminalFontPack fontPack in TerminalAssetPackPostProcessor.NewFontPacks)
            {
                _fontPacks.Add(fontPack);
            }
            TerminalAssetPackPostProcessor.NewFontPacks.Clear();

            if (_fontPacks.Count == 0)
            {
                _fontPacks.Clear();
                _fontPacks.AddRange(LoadAll<TerminalFontPack>());
            }

            if (_themePacks.Count == 0)
            {
                _themePacks.Clear();
                _themePacks.AddRange(LoadAll<TerminalThemePack>());
            }

            TerminalUI terminal = target as TerminalUI;
            if (!force && _lastSeen == terminal)
            {
                return;
            }

            _fontsByPrefix.Clear();
            _fontKeyCacheStale = true;
            _secondFontKeyCacheStale = true;
            CollectFonts(terminal, _fontsByPrefix);

            _persistThemeChanges = false;
            StopCyclingFonts();
            StopCyclingThemes();
            _themeIndex = null;
            _fontKey = null;
            _secondFontKey = null;
            _lastSeen = terminal;
        }

        private void EditorUpdate()
        {
            if (_isCyclingThemes)
            {
                if (_timer.Elapsed < _lastThemeCycleTime + CycleInterval)
                {
                    return;
                }

                TerminalUI terminal = target as TerminalUI;
                if (terminal != null && terminal._themePack._themeNames is { Count: > 0 })
                {
                    int themeCount = terminal._themePack._themeNames.Count;
                    int newThemeIndex = ((_themeIndex ?? -1) + 1) % themeCount;
                    newThemeIndex = (newThemeIndex + themeCount) % themeCount;
                    terminal.SetTheme(terminal._themePack._themeNames[newThemeIndex], persist: _persistThemeChanges);
                    _themeIndex = newThemeIndex;
                }

                _lastThemeCycleTime = _timer.Elapsed;
            }

            if (_isCyclingFonts)
            {
                if (_timer.Elapsed < _lastFontCycleTime + CycleInterval)
                {
                    return;
                }

                TerminalUI terminal = target as TerminalUI;
                if (terminal != null && terminal._fontPack._fonts is { Count: > 0 })
                {
                    List<Font> fonts = terminal._fontPack._fonts;
                    Font currentFont = GetCurrentlySelectedFont(terminal);
                    int fontIndex = fonts.IndexOf(currentFont);
                    int fontCount = fonts.Count;
                    Font newFont = null;
                    for (int offset = 1; offset <= fontCount; ++offset)
                    {
                        Font candidate = fonts[(fontIndex + offset) % fontCount];
                        if (candidate != null && candidate != currentFont)
                        {
                            newFont = candidate;
                            break;
                        }
                    }

                    if (newFont != null)
                    {
                        terminal.SetFont(newFont, persist: _persistThemeChanges);
                        TrySetFontKeysFromFont(newFont);
                    }
                }

                _lastFontCycleTime = _timer.Elapsed;
            }
        }

        private Font GetCurrentlySelectedFont(TerminalUI terminal)
        {
            if (_fontKey is not int fontKey || _secondFontKey is not int secondFontKey)
            {
                return terminal.CurrentFont;
            }

            try
            {
                return FontByKeys(fontKey, secondFontKey);
            }
            catch
            {
                return terminal.CurrentFont;
            }
        }

        private Font FontByKeys(int fontKey, int secondFontKey)
        {
            string[] fontKeys = FontKeys();
            SortedDictionary<string, Font> availableFonts = _fontsByPrefix[fontKeys[fontKey]];
            return availableFonts[SecondFontKeys(availableFonts)[secondFontKey]];
        }

        private void RefreshCommandCaches()
        {
            _allCommands.Clear();
            _defaultCommands.Clear();
            _nonDefaultCommands.Clear();
            foreach (var (method, attribute) in CommandShell.RegisteredCommands.Value)
            {
                string commandName = attribute.Name;
                _allCommands.Add(commandName);
                if (attribute.Default)
                {
                    _defaultCommands.Add(commandName);
                }
                else
                {
                    _nonDefaultCommands.Add(commandName);
                }
            }
        }

        private void RenderCyclingPreviews()
        {
            EditorGUILayout.Space(10);
            EditorGUILayout.BeginHorizontal();
            try
            {
                EditorGUILayout.LabelField("Preview", EditorStyles.boldLabel);
                bool oldPersistThemeChanges = _persistThemeChanges;
                _persistThemeChanges = GUILayout.Toggle(_persistThemeChanges, "Persist Theme Changes");

                if (oldPersistThemeChanges != _persistThemeChanges)
                {
                    StopCyclingFonts();
                    StopCyclingThemes();
                }
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }

            if (Application.isPlaying)
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    TryCyclingThemes();
                    TryCyclingFonts();
                }
                finally
                {
                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.BeginHorizontal();
            try
            {
                TrySetRandomTheme();
                TrySetRandomFont();
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space();
        }

        private void TrySetRandomTheme()
        {
            if (_isCyclingThemes)
            {
                return;
            }

            bool clicked = _persistThemeChanges ? GUILayout.Button("Set Random Theme", _impactButtonStyle) : GUILayout.Button("Set Random Theme ");

            if (clicked)
            {
                TerminalUI terminal = target as TerminalUI;
                if (terminal != null && terminal._themePack != null && terminal._themePack._themeNames is { Count: > 0 })
                {
                    int newThemeIndex;
                    do
                    {
                        newThemeIndex = ThreadLocalRandom.Instance.Next(terminal._themePack._themeNames.Count);
                    } while (newThemeIndex == _themeIndex && terminal._themePack._themeNames.Count != 1);
                    terminal.SetTheme(terminal._themePack._themeNames[newThemeIndex], persist: _persistThemeChanges);
                    _themeIndex = newThemeIndex;
                }
            }
        }

        private void TrySetRandomFont()
        {
            if (_isCyclingFonts)
            {
                return;
            }

            bool clicked = _persistThemeChanges ? GUILayout.Button("Set Random Font", _impactButtonStyle) : GUILayout.Button("Set Random Font ");

            if (clicked)
            {
                TerminalUI terminal = target as TerminalUI;
                if (terminal != null && terminal._fontPack != null && terminal._fontPack._fonts is { Count: > 0 })
                {
                    Font newFont = terminal.SetRandomFont(persist: _persistThemeChanges);
                    if (newFont != null)
                    {
                        TrySetFontKeysFromFont(newFont);
                    }
                }
            }
        }

        private void TryCyclingFonts()
        {
            if (_isCyclingFonts)
            {
                if (GUILayout.Button("Stop Cycling Fonts"))
                {
                    StopCyclingFonts();
                }
            }
            else
            {
                bool clicked = _persistThemeChanges ? GUILayout.Button("Start Cycling Fonts", _impactButtonStyle) : GUILayout.Button("Start Cycling Fonts");
                if (clicked)
                {
                    StartCyclingFonts();
                }
            }
        }

        private void StartCyclingFonts()
        {
            if (_isCyclingFonts)
            {
                return;
            }
            _isCyclingFonts = true;
            _lastFontCycleTime = null;
        }

        private void StopCyclingFonts()
        {
            _isCyclingFonts = false;
        }

        private void TryCyclingThemes()
        {
            if (_isCyclingThemes)
            {
                if (GUILayout.Button("Stop Cycling Themes"))
                {
                    StopCyclingThemes();
                }
            }
            else
            {
                bool clicked = _persistThemeChanges ? GUILayout.Button("Start Cycling Themes", _impactButtonStyle) : GUILayout.Button("Start Cycling Themes");
                if (clicked)
                {
                    StartCyclingThemes();
                }
            }
        }

        private void StartCyclingThemes()
        {
            if (_isCyclingThemes)
            {
                return;
            }

            _isCyclingThemes = true;
            _lastThemeCycleTime = null;
        }

        private void StopCyclingThemes()
        {
            _isCyclingThemes = false;
        }

        private void TrySetFontKeysFromFont(Font font)
        {
            int firstIndex = 0;
            bool foundFont = false;
            foreach (KeyValuePair<string, SortedDictionary<string, Font>> fontKeyEntry in _fontsByPrefix)
            {
                int secondIndex = 0;
                foreach (KeyValuePair<string, Font> secondFontKeyEntry in fontKeyEntry.Value)
                {
                    if (secondFontKeyEntry.Value == font)
                    {
                        _fontKey = firstIndex;
                        _secondFontKey = secondIndex;
                        foundFont = true;
                        break;
                    }

                    ++secondIndex;
                }

                if (foundFont)
                {
                    break;
                }

                ++firstIndex;
            }
        }

        private bool CheckForThemingAndFontChanges(TerminalUI terminal)
        {
            bool anyChanged = false;
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Pack Selection", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            try
            {
                if (_themePacks.Count == 0)
                {
                    GUILayout.Label("NO THEME PACKS", _impactLabelStyle);
                }
                else
                {
                    if (!_themePackIndex.HasValue)
                    {
                        int foundPackIndex = _themePacks.IndexOf(terminal._themePack);
                        _themePackIndex = foundPackIndex < 0 ? null : foundPackIndex;
                    }

                    if (!_themePackIndex.HasValue)
                    {
                        GUILayout.Label("Select Theme Pack:");
                    }

                    int selectedThemePackIndex = EditorGUILayout.Popup(_themePackIndex.GetValueOrDefault(-1), PackNames(_themePacks));
                    _themePackIndex = selectedThemePackIndex < 0 ? null : selectedThemePackIndex;
                    if (_themePackIndex is int themePackIndex && 0 <= themePackIndex && themePackIndex < _themePacks.Count)
                    {
                        TerminalThemePack themePack = _themePacks[themePackIndex];
                        bool clicked = themePack != terminal._themePack ? GUILayout.Button("Set Theme Pack", _impactButtonStyle) : GUILayout.Button("Set Theme Pack");
                        if (clicked)
                        {
                            if (themePack != terminal._themePack)
                            {
                                terminal._themePack = themePack;
                                int foundThemeIndex = themePack._themeNames.IndexOf(terminal.CurrentTheme);
                                _themeIndex = foundThemeIndex < 0 ? null : foundThemeIndex;
                                if (!_themeIndex.HasValue)
                                {
                                    terminal._persistedTheme = string.Empty;
                                }

                                anyChanged = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            try
            {
                if (_fontPacks.Count == 0)
                {
                    GUILayout.Label("NO FONT PACKS", _impactLabelStyle);
                }
                else
                {
                    if (!_fontPackIndex.HasValue)
                    {
                        int foundPackIndex = _fontPacks.IndexOf(terminal._fontPack);
                        _fontPackIndex = foundPackIndex < 0 ? null : foundPackIndex;
                    }

                    if (!_fontPackIndex.HasValue)
                    {
                        GUILayout.Label("Select Font Pack:");
                    }

                    int selectedFontPackIndex = EditorGUILayout.Popup(_fontPackIndex.GetValueOrDefault(-1), PackNames(_fontPacks));
                    _fontPackIndex = selectedFontPackIndex < 0 ? null : selectedFontPackIndex;
                    if (_fontPackIndex is int fontPackIndex && 0 <= fontPackIndex && fontPackIndex < _fontPacks.Count)
                    {
                        TerminalFontPack fontPack = _fontPacks[fontPackIndex];
                        bool clicked = fontPack != terminal._fontPack ? GUILayout.Button("Set Font Pack", _impactButtonStyle) : GUILayout.Button("Set Font Pack");
                        if (clicked)
                        {
                            if (fontPack != terminal._fontPack)
                            {
                                _fontsByPrefix.Clear();
                                _fontKey = null;
                                _secondFontKey = null;
                                terminal._fontPack = fontPack;
                                if (!terminal._fontPack._fonts.Contains(terminal.CurrentFont))
                                {
                                    terminal._persistedFont = null;
                                }

                                anyChanged = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Theming", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            try
            {
                if (terminal._themePack != null)
                {
                    if (!_themeIndex.HasValue)
                    {
                        int foundThemeIndex = terminal._themePack._themeNames.IndexOf(terminal.CurrentTheme);
                        _themeIndex = foundThemeIndex < 0 ? null : foundThemeIndex;
                    }

                    if (!_themeIndex.HasValue)
                    {
                        GUILayout.Label("Select Theme:");
                    }

                    int selectedThemeIndex = EditorGUILayout.Popup(_themeIndex.GetValueOrDefault(-1), FriendlyThemeNames(terminal._themePack));
                    _themeIndex = selectedThemeIndex < 0 ? null : selectedThemeIndex;

                    if (_themeIndex is int themeIndex && 0 <= themeIndex && themeIndex < terminal._themePack._themeNames.Count)
                    {
                        string selectedTheme = terminal._themePack._themeNames[themeIndex];
                        GUIContent setThemeContent = new("Set Theme", $"Will set the current theme to {LogTextSanitizer.Sanitize(selectedTheme)}");
                        bool clicked = !string.Equals(selectedTheme, terminal._persistedTheme, StringComparison.OrdinalIgnoreCase)
                            ? GUILayout.Button(setThemeContent, _impactButtonStyle)
                            : GUILayout.Button(setThemeContent);
                        if (clicked)
                        {
                            terminal.SetTheme(selectedTheme, persist: true);
                            anyChanged = true;
                        }
                    }
                }
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }

            CollectFonts(terminal, _fontsByPrefix);
            bool fontsUpdated = RenderSelectableFonts(terminal);
            bool textSizeUpdated = RenderTextSizeControl(terminal);
            bool motionUpdated = RenderMotionPresetControl(terminal);
            return anyChanged || fontsUpdated || textSizeUpdated || motionUpdated;
        }

        private bool RenderMotionPresetControl(TerminalUI terminal)
        {
            terminal.EnsureMotionPresetMigrated();
            int currentIndex = TerminalMotionPresetMetrics.ToOptionIndex(terminal.CurrentMotionPreset);
            EditorGUILayout.BeginHorizontal();
            try
            {
                EditorGUILayout.PrefixLabel("Motion");
                int selectedIndex = GUILayout.Toolbar(currentIndex, MotionPresetLabels);
                if (selectedIndex == currentIndex)
                {
                    return false;
                }

                Undo.RecordObject(terminal, "Change Terminal Motion Preset");
                terminal.SetMotionPreset(TerminalMotionPresetMetrics.FromOptionIndex(selectedIndex), persist: true);
                return true;
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }
        }

        private bool RenderTextSizeControl(TerminalUI terminal)
        {
            int currentIndex = TerminalTextSizeMetrics.ToOptionIndex(terminal.CurrentTextSize);
            EditorGUILayout.BeginHorizontal();
            try
            {
                EditorGUILayout.PrefixLabel("Text Size");
                int selectedIndex = GUILayout.Toolbar(currentIndex, TextSizeLabels);
                if (selectedIndex == currentIndex)
                {
                    return false;
                }

                Undo.RecordObject(terminal, "Change Terminal Text Size");
                terminal.SetTextSize(TerminalTextSizeMetrics.FromOptionIndex(selectedIndex), persist: true);
                return true;
            }
            finally
            {
                EditorGUILayout.EndHorizontal();
            }
        }

        private bool CheckForSimpleProperties(TerminalUI terminal)
        {
            bool anyChanged = false;

            if (terminal._ignoredLogTypes == null)
            {
                terminal._ignoredLogTypes = new List<TerminalLogType>();
                anyChanged = true;
            }

            if (terminal._disabledCommands == null)
            {
                terminal._disabledCommands = new List<string>();
                anyChanged = true;
            }

            _seenLogTypes.Clear();
            int ignoredLogTypeCount = terminal._ignoredLogTypes.Count;
            for (int i = ignoredLogTypeCount - 1; 0 <= i; --i)
            {
                TerminalLogType logType = terminal._ignoredLogTypes[i];
                int count = 0;
                if (Enum.IsDefined(typeof(TerminalLogType), logType) && (!_seenLogTypes.TryGetValue(logType, out count) || count <= 1))
                {
                    _seenLogTypes[logType] = count + 1;
                    continue;
                }

                _seenLogTypes[logType] = count + 1;
                anyChanged = true;
                terminal._ignoredLogTypes.RemoveAt(i);
            }

            return anyChanged;
        }

        private bool CheckForIgnoredCommandUpdates(TerminalUI terminal)
        {
            bool anyChanged = false;
            _intermediateResults.Clear();
            _intermediateResults.UnionWith(_nonDefaultCommands);
            if (!terminal.ignoreDefaultCommands)
            {
                _intermediateResults.UnionWith(_defaultCommands);
            }
            _intermediateResults.ExceptWith(terminal._disabledCommands);

            if (0 < _intermediateResults.Count)
            {
                string[] ignorableCommands = new string[_intermediateResults.Count];
                _intermediateResults.CopyTo(ignorableCommands, 0);
                LogTextSanitizer.SanitizeInto(ignorableCommands, ref _ignorableCommandLabels);

                EditorGUILayout.BeginHorizontal();
                try
                {
                    _commandIndex = EditorGUILayout.Popup(_commandIndex, _ignorableCommandLabels);

                    if (0 <= _commandIndex && _commandIndex < ignorableCommands.Length)
                    {
                        string ignorableCommand = ignorableCommands[_commandIndex];
                        GUIContent ignoreContent = new("Ignore Command", $"Ignores the {LogTextSanitizer.Sanitize(ignorableCommand)} command");
                        if (GUILayout.Button(ignoreContent))
                        {
                            terminal._disabledCommands.Add(ignorableCommand);
                            anyChanged = true;
                        }
                    }
                }
                finally
                {
                    EditorGUILayout.EndHorizontal();
                }
            }

            return anyChanged;
        }

        private bool CheckForDisabledCommandProblems(TerminalUI terminal)
        {
            bool anyChanged = false;
            _seenCommands.Clear();
            _seenCommands.UnionWith(terminal._disabledCommands);

            if (
                _seenCommands.Count != terminal._disabledCommands.Count
                || terminal._disabledCommands.Exists(command =>
                {
                    return !_allCommands.Contains(command);
                })
            )
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Cleanup Disabled Commands"))
                    {
                        _seenCommands.Clear();
                        int disabledCommandCount = terminal._disabledCommands.Count;
                        for (int i = disabledCommandCount - 1; 0 <= i; --i)
                        {
                            string command = terminal._disabledCommands[i];
                            if (!_seenCommands.Add(command))
                            {
                                terminal._disabledCommands.RemoveAt(i);
                                anyChanged = true;
                                continue;
                            }

                            if (!_allCommands.Contains(command))
                            {
                                terminal._disabledCommands.RemoveAt(i);
                                anyChanged = true;
                            }
                        }
                    }
                    GUILayout.FlexibleSpace();
                }
                finally
                {
                    EditorGUILayout.EndHorizontal();
                }
            }

            return anyChanged;
        }

        private void TryMatchExistingFont(TerminalUI terminal)
        {
            if (_fontKey.HasValue || _secondFontKey.HasValue || terminal.CurrentFont == null)
            {
                return;
            }

            TrySetFontKeysFromFont(terminal.CurrentFont);
        }

        private bool RenderSelectableFonts(TerminalUI terminal)
        {
            if (_fontsByPrefix is not { Count: > 0 })
            {
                return false;
            }

            TryMatchExistingFont(terminal);

            bool anyChanged = false;
            int? currentFontKey = _fontKey;
            EditorGUILayout.BeginHorizontal();
            try
            {
                if (terminal._fontPack != null)
                {
                    if (!_fontKey.HasValue || !_secondFontKey.HasValue)
                    {
                        GUILayout.Label("Select Font:");
                    }

                    string[] fontKeys = FontKeys();
                    int selectedFontKeyIndex = EditorGUILayout.Popup(_fontKey.GetValueOrDefault(-1), _fontKeyLabels);
                    _fontKey = selectedFontKeyIndex < 0 ? null : selectedFontKeyIndex;

                    if (currentFontKey != _fontKey)
                    {
                        _secondFontKey = null;
                    }

                    if (_fontKey is int fontKeyIndex && 0 <= fontKeyIndex && fontKeyIndex < _fontKeyCache.Length)
                    {
                        string selectedFontKey = fontKeys[fontKeyIndex];
                        SortedDictionary<string, Font> availableFonts = _fontsByPrefix[selectedFontKey];
                        string[] secondFontKeys = SecondFontKeys(availableFonts);

                        Font selectedFont = null;
                        switch (secondFontKeys.Length)
                        {
                            case > 1:
                            {
                                int selectedSecondFontKeyIndex = EditorGUILayout.Popup(_secondFontKey.GetValueOrDefault(-1), _secondFontKeyLabels);
                                _secondFontKey = selectedSecondFontKeyIndex < 0 ? null : selectedSecondFontKeyIndex;

                                if (_secondFontKey is int secondFontKeyIndex && 0 <= secondFontKeyIndex && secondFontKeyIndex < secondFontKeys.Length)
                                {
                                    selectedFont = availableFonts[secondFontKeys[secondFontKeyIndex]];
                                }

                                break;
                            }
                            case 1:
                            {
                                selectedFont = null;
                                foreach (Font font in availableFonts.Values)
                                {
                                    selectedFont = font;
                                    break;
                                }
                                break;
                            }
                        }

                        if (selectedFont != null)
                        {
                            GUIContent setFontContent = new("Set Font", $"Update the terminal's font to {LogTextSanitizer.Sanitize(selectedFont.name)}");
                            bool clicked = selectedFont != terminal._persistedFont ? GUILayout.Button(setFontContent, _impactButtonStyle) : GUILayout.Button(setFontContent);
                            if (clicked)
                            {
                                terminal.SetFont(selectedFont, persist: true);
                                anyChanged = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                GUILayout.EndHorizontal();
            }

            return anyChanged;
        }
    }
#endif
}
