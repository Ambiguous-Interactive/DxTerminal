namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WatchEntry = Backend.CommandWatchRegistry.WatchEntry;
    using WatchValueRole = Backend.CommandWatchRegistry.WatchValueRole;

    /*
        UI Toolkit view for the Watches milestone (#244, board S3): the tab
        grid (name, value, source, HUD pin toggle) and the corner HUD panel
        that keeps pinned values on screen while the terminal is closed.
        Build the grid on first display. After that, rebuild the rows for
        registry or tier changes and update only the values that change.
     */
    internal sealed class TerminalWatchesView
    {
        private const string ValueClassPrefix = "terminal-watches-value--";

        internal VisualElement Root
        {
            get { return _root; }
        }

        internal VisualElement HudRoot
        {
            get { return _hudRoot; }
        }

        internal int VisibleCount
        {
            get { return _entries.Count; }
        }

        private readonly VisualElement _root;
        private VisualElement _tabParent;
        private readonly VisualElement _hudSpace;
        private readonly VisualElement _hudRoot;
        private readonly VisualElement _hudRows;
        private ScrollView _scroll;
        private VisualElement _rows;
        private Label _emptyLabel;
        private readonly Action<string, bool> _onPinToggled;
        private readonly List<WatchEntry> _entries = new();
        private readonly List<WatchEntry> _hudEntries = new();
        private readonly List<WatchRowBinding> _rowBindings = new();
        private readonly List<HudRowBinding> _hudBindings = new();
        private bool _tabAttached;
        private Vector4? _hudInsets;

        private CommandWatchRegistry _lastRegistry;
        private long _lastVersion = -1;
        private CommandTier _lastTier;
        private bool _lastHudEnabled;
        private int _lastHudMaxRows;
        private TerminalHudCorner _lastHudCorner = TerminalHudCorner.BottomRight;
        private bool _visible;
        private bool _rowsPending;

        internal TerminalWatchesView(VisualElement tabParent, VisualElement hudParent, Action<string, bool> onPinToggled)
        {
            _onPinToggled = onPinToggled;
            _tabParent = tabParent;

            _root = new VisualElement { name = "TerminalWatchesView" };
            _root.AddToClassList("terminal-watches");
            _root.style.display = DisplayStyle.None;

            /*
                The tab tree may not exist yet (the HUD builds while the
                terminal has never opened); attach lazily on first use.
             */
            if (_tabParent != null)
            {
                _tabParent.Add(_root);
                _tabAttached = true;
            }

            // Reserve only the part of the game screen outside the terminal.
            _hudSpace = new VisualElement { name = "TerminalWatchesHudSpace", pickingMode = PickingMode.Ignore };
            _hudSpace.style.position = Position.Absolute;
            SetHudInsets(Vector4.zero);
            _hudRoot = new VisualElement { name = "TerminalWatchesHud", pickingMode = PickingMode.Ignore };
            _hudRoot.AddToClassList("terminal-watches-hud");
            _hudRoot.style.display = DisplayStyle.None;

            Label hudHeader = new("Watches") { name = "TerminalWatchesHudHeader", pickingMode = PickingMode.Ignore };
            hudHeader.AddToClassList("terminal-watches-hud-header");
            _hudRoot.Add(hudHeader);

            _hudRows = new VisualElement { name = "TerminalWatchesHudRows" };
            _hudRows.AddToClassList("terminal-watches-hud-rows");
            _hudRoot.Add(_hudRows);

            if (hudParent != null)
            {
                hudParent.Add(_hudSpace);
                _hudSpace.Add(_hudRoot);
                _hudSpace.RegisterCallback<GeometryChangedEvent>(OnHudGeometryChanged);
                _hudRoot.RegisterCallback<GeometryChangedEvent>(OnHudGeometryChanged);
            }
        }

        private static Label CreateHeaderLabel(string elementName, string text, string columnClass)
        {
            Label label = new(text) { name = elementName, pickingMode = PickingMode.Ignore };
            label.AddToClassList("terminal-watches-header-label");
            label.AddToClassList(columnClass);
            return label;
        }

        internal void SetHudInsets(Vector4 insets)
        {
            if (_hudInsets.HasValue && _hudInsets.GetValueOrDefault().Equals(insets))
            {
                return;
            }

            _hudInsets = insets;
            _hudSpace.style.left = insets.x;
            _hudSpace.style.top = insets.y;
            _hudSpace.style.right = insets.z;
            _hudSpace.style.bottom = insets.w;
        }

        internal void SetVisible(bool visible)
        {
            EnsureAttached();
            if (_visible == visible)
            {
                return;
            }
            _visible = visible;
            PopulateRowsIfNeeded();
            _root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            FitTable();
        }

        /// <summary>
        ///     Binds the tab grid to the terminal container. The view can be
        ///     created before the first open (the HUD builds while closed),
        ///     and a SetupUI rebuild can produce a fresh container, so the
        ///     binding re-resolves and the grid re-homes on every rebuild.
        /// </summary>
        internal void AttachTabTo(VisualElement tabParent)
        {
            if (_tabParent == tabParent && _tabAttached)
            {
                return;
            }

            if (_root.parent != null)
            {
                _root.parent.Remove(_root);
            }

            _tabAttached = false;
            _tabParent = tabParent;
            EnsureAttached();
            PopulateRowsIfNeeded();
        }

        /// <summary>
        ///     Rebuilds the tab rows and the HUD row set when the registry's
        ///     version, tier, or HUD settings changed since the last pass;
        ///     otherwise this is one version compare.
        /// </summary>
        internal void RefreshIfNeeded(CommandWatchRegistry watches, CommandTier tier, bool hudEnabled, int hudMaxRows, TerminalHudCorner hudCorner)
        {
            EnsureAttached();
            if (watches == null)
            {
                return;
            }

            bool hudSettingsChanged = _lastHudEnabled != hudEnabled || _lastHudMaxRows != hudMaxRows || _lastHudCorner != hudCorner;
            bool registryChanged = !ReferenceEquals(_lastRegistry, watches) || _lastVersion != watches.Version || _lastTier != tier;
            if (!registryChanged && !hudSettingsChanged)
            {
                return;
            }

            _lastRegistry = watches;
            _lastVersion = watches.Version;
            _lastTier = tier;
            _lastHudEnabled = hudEnabled;
            _lastHudMaxRows = hudMaxRows;
            _lastHudCorner = hudCorner;

            watches.CollectVisibleEntries(tier, _entries);
            TerminalWatchesModel.BuildHudRows(_entries, hudMaxRows, _hudEntries);

            if (registryChanged)
            {
                // Release stale pins and tier-restricted values even if the tab stays hidden.
                _rows?.Clear();
                _rowBindings.Clear();
                _rowsPending = true;
                PopulateRowsIfNeeded();
            }

            ApplyHudLayout(hudCorner, hudEnabled && _hudEntries.Count != 0);
            RebuildHudRows();
        }

        /// <summary>
        ///     Compares and writes every visible value cell (tab and HUD).
        ///     Unchanged values write nothing and allocate nothing, so the
        ///     4 Hz sampler can run against an idle HUD for free.
        /// </summary>
        internal void RefreshValues()
        {
            EnsureAttached();
            int bindingCount = _rowBindings.Count;
            for (int index = 0; index < bindingCount; ++index)
            {
                _rowBindings[index].Refresh();
            }

            int hudBindingCount = _hudBindings.Count;
            for (int index = 0; index < hudBindingCount; ++index)
            {
                _hudBindings[index].Refresh();
            }
        }

        private void BuildGrid()
        {
            VisualElement header = new() { name = "TerminalWatchesGridHeader" };
            header.AddToClassList("terminal-watches-header");
            header.Add(CreateHeaderLabel("TerminalWatchesHeaderName", "Name", "terminal-watches-column--name"));
            header.Add(CreateHeaderLabel("TerminalWatchesHeaderValue", "Value", "terminal-watches-column--value"));
            header.Add(CreateHeaderLabel("TerminalWatchesHeaderSource", "Source", "terminal-watches-column--source"));
            header.Add(CreateHeaderLabel("TerminalWatchesHeaderHud", "HUD", "terminal-watches-column--hud"));
            _scroll = new ScrollView { name = "TerminalWatchesScroll", focusable = false };
            _scroll.AddToClassList("terminal-watches-scroll");
            TerminalScrollBar.Attach(_scroll, "TerminalPanelThumb");
            _scroll.Add(header);
            _rows = new VisualElement { name = "TerminalWatchesRows" };
            _scroll.Add(_rows);
            _root.Add(_scroll);
            _root.RegisterCallback<GeometryChangedEvent>(OnBoundsChanged);
            _hudRoot.RegisterCallback<GeometryChangedEvent>(OnBoundsChanged);

            _emptyLabel = new Label("No watches visible at this tier.") { name = "TerminalWatchesEmpty", pickingMode = PickingMode.Ignore };
            _emptyLabel.AddToClassList("terminal-watches-empty");
            _emptyLabel.style.display = DisplayStyle.None;
            _root.Add(_emptyLabel);
        }

        private void PopulateRowsIfNeeded()
        {
            // The HUD can sample the registry before the terminal has a tab parent.
            if (!_rowsPending || !_visible || !_tabAttached)
            {
                return;
            }

            if (_rows == null)
            {
                BuildGrid();
            }

            _rowsPending = false;
            int entryCount = _entries.Count;
            for (int index = 0; index < entryCount; ++index)
            {
                WatchEntry entry = _entries[index];
                VisualElement row = new() { name = "TerminalWatchesRow" };
                row.AddToClassList("terminal-watches-row");

                Label name = new(entry.Name) { name = "TerminalWatchesName", pickingMode = PickingMode.Ignore };
                name.AddToClassList("terminal-watches-name");
                name.AddToClassList("terminal-watches-column--name");
                row.Add(name);

                Label value = new() { name = "TerminalWatchesValue", pickingMode = PickingMode.Ignore };
                value.AddToClassList("terminal-watches-value");
                value.AddToClassList("terminal-watches-column--value");
                row.Add(value);

                Label source = new(entry.Source) { name = "TerminalWatchesSource", pickingMode = PickingMode.Ignore };
                source.AddToClassList("terminal-watches-source");
                source.AddToClassList("terminal-watches-column--source");
                row.Add(source);

                Button pin = new(() =>
                {
                    _onPinToggled?.Invoke(entry.Name, !entry.Pinned);
                })
                {
                    name = "TerminalWatchesPin",
                    text = entry.Pinned ? TerminalWatchesModel.PinnedLabel : TerminalWatchesModel.PinLabel,
                };
                pin.AddToClassList("terminal-watches-pin");
                pin.AddToClassList("terminal-watches-column--hud");
                pin.EnableInClassList("terminal-watches-pin--pinned", entry.Pinned);
                row.Add(pin);

                _rows.Add(row);
                _rowBindings.Add(new WatchRowBinding(entry, value));
            }

            _emptyLabel.style.display = entryCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshValues();
        }

        private void RebuildHudRows()
        {
            _hudRows.Clear();
            _hudBindings.Clear();

            int hudCount = _hudEntries.Count;
            for (int index = 0; index < hudCount; ++index)
            {
                WatchEntry entry = _hudEntries[index];
                VisualElement row = new() { name = "TerminalWatchesHudRow" };
                row.AddToClassList("terminal-watches-hud-row");

                Label name = new(entry.Name) { name = "TerminalWatchesHudName", pickingMode = PickingMode.Ignore };
                name.AddToClassList("terminal-watches-hud-name");
                row.Add(name);

                Label value = new() { name = "TerminalWatchesHudValue", pickingMode = PickingMode.Ignore };
                value.AddToClassList("terminal-watches-hud-value");
                row.Add(value);

                _hudRows.Add(row);
                _hudBindings.Add(new HudRowBinding(entry, value));
            }

            RefreshValues();
        }

        private void OnHudGeometryChanged(GeometryChangedEvent evt)
        {
            Rect bounds = _hudRoot.layout;
            Rect space = _hudSpace.layout;
            bool fits = 0f <= bounds.xMin && 0f <= bounds.yMin && bounds.xMax <= space.width && bounds.yMax <= space.height;
            if (_hudRoot.visible != fits)
            {
                // Hidden elements still measure, so the pin can return when there is room.
                _hudRoot.visible = fits;
            }
        }

        private void ApplyHudLayout(TerminalHudCorner corner, bool show)
        {
            _hudRoot.EnableInClassList("terminal-watches-hud--bottom-right", corner == TerminalHudCorner.BottomRight);
            _hudRoot.EnableInClassList("terminal-watches-hud--bottom-left", corner == TerminalHudCorner.BottomLeft);
            _hudRoot.EnableInClassList("terminal-watches-hud--top-right", corner == TerminalHudCorner.TopRight);
            _hudRoot.EnableInClassList("terminal-watches-hud--top-left", corner == TerminalHudCorner.TopLeft);
            _hudRoot.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            FitTable();
        }

        private void OnBoundsChanged(GeometryChangedEvent evt)
        {
            FitTable();
        }

        /*
            The HUD belongs to a separate document on the same panel. Use
            panel coordinates to reserve only the intersecting edge. The
            outer tab keeps its size so changing the scroll margins cannot
            feed its own measurement back into the next layout.
         */
        private void FitTable()
        {
            if (_scroll == null)
            {
                return;
            }

            const float Gap = 6f;
            const float FullTableWidth = 620f;
            // Leave room for the column labels and a two-line row at the largest size.
            const float HeaderAndOneRow = 102f;
            bool top = _lastHudCorner is TerminalHudCorner.TopLeft or TerminalHudCorner.TopRight;
            bool left = _lastHudCorner is TerminalHudCorner.TopLeft or TerminalHudCorner.BottomLeft;
            float horizontal = 0f;
            float vertical = 0f;
            StyleLength topOffset = StyleKeyword.Null;
            StyleLength rowLimit = StyleKeyword.Null;
            StyleEnum<Visibility> visibility = StyleKeyword.Null;
            if (_visible && _lastHudEnabled && _hudEntries.Count != 0 && _hudRoot.parent != null && _root.panel != null && _root.panel == _hudRoot.panel)
            {
                Rect grid = _root.worldBound;
                Rect hud = _hudRoot.worldBound;
                float rowHeight = _hudRows.childCount == 0 ? 0f : _hudRows[0].layout.height;
                float expandedHeight = hud.height - _hudRows.layout.height + rowHeight * _hudEntries.Count;
                if (top && 0f < grid.height && 0f < hud.height)
                {
                    float offset = grid.yMin - _hudRoot.parent.worldBound.yMin;
                    if (0f < offset && offset < expandedHeight + 20f)
                    {
                        // Leave the tab buttons above the top HUD accessible.
                        topOffset = offset;
                        hud.y = grid.yMin;
                    }
                }
                if (grid.Overlaps(hud))
                {
                    float side = (left ? hud.xMax - grid.xMin : grid.xMax - hud.xMin) + Gap;
                    if (FullTableWidth <= grid.width - side)
                    {
                        horizontal = side;
                    }
                    else
                    {
                        vertical = (top ? hud.yMax - grid.yMin : grid.yMax - hud.yMin) + Gap;
                        if (0f < rowHeight)
                        {
                            // Reserve at least one usable row. Extra pins remain in the scrollable table.
                            float available = grid.height - HeaderAndOneRow - (vertical - _hudRows.layout.height);
                            int rows = Mathf.FloorToInt(available / rowHeight);
                            if (rows < 1)
                            {
                                visibility = Visibility.Hidden;
                                vertical = 0f;
                            }
                            else if (rows < _hudEntries.Count)
                            {
                                rowLimit = rows * rowHeight;
                                vertical = vertical - _hudRows.layout.height + rows * rowHeight;
                            }
                        }
                    }
                }
            }

            _hudRoot.style.top = topOffset;
            _hudRoot.style.visibility = visibility;
            _hudRows.style.maxHeight = rowLimit;
            _scroll.style.marginLeft = left ? horizontal : 0f;
            _scroll.style.marginRight = left ? 0f : horizontal;
            _scroll.style.marginTop = top ? vertical : 0f;
            _scroll.style.marginBottom = top ? 0f : vertical;
        }

        private void EnsureAttached()
        {
            if (_tabAttached || _tabParent == null)
            {
                return;
            }

            _tabParent.Add(_root);
            _tabAttached = true;
        }

        /*
            One binding per rendered row. Refresh compares the entry's live
            value text and role against what the labels carry, so a steady
            value rewrites nothing (the zero-allocation idle HUD pin) and a
            changed value is the only text write. Pin state never syncs
            here: every pin change bumps the registry version, which
            rebuilds the rows.
         */
        private sealed class WatchRowBinding
        {
            private readonly WatchEntry _entry;
            private readonly Label _value;
            private WatchValueRole _role = WatchValueRole.Body;

            internal WatchRowBinding(WatchEntry entry, Label value)
            {
                _entry = entry;
                _value = value;
            }

            internal void Refresh()
            {
                string expected = _entry.HasValue ? _entry.ValueText : TerminalWatchesModel.UnsampledValueText;
                if (!string.Equals(_value.text, expected, StringComparison.Ordinal))
                {
                    _value.text = expected;
                }

                if (_role != _entry.Role)
                {
                    _value.EnableInClassList($"{ValueClassPrefix}{TerminalWatchesModel.ValueClassName(_role)}", false);
                    _role = _entry.Role;
                    _value.EnableInClassList($"{ValueClassPrefix}{TerminalWatchesModel.ValueClassName(_role)}", true);
                }
            }
        }

        private sealed class HudRowBinding
        {
            private readonly WatchEntry _entry;
            private readonly Label _value;
            private WatchValueRole _role = WatchValueRole.Body;

            internal HudRowBinding(WatchEntry entry, Label value)
            {
                _entry = entry;
                _value = value;
            }

            internal void Refresh()
            {
                string expected = _entry.HasValue ? _entry.ValueText : TerminalWatchesModel.UnsampledValueText;
                if (!string.Equals(_value.text, expected, StringComparison.Ordinal))
                {
                    _value.text = expected;
                }

                if (_role != _entry.Role)
                {
                    _value.EnableInClassList($"{ValueClassPrefix}{TerminalWatchesModel.ValueClassName(_role)}", false);
                    _role = _entry.Role;
                    _value.EnableInClassList($"{ValueClassPrefix}{TerminalWatchesModel.ValueClassName(_role)}", true);
                }
            }
        }
    }
}
