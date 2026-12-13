#if UNITY_6000_0_OR_NEWER && (UNITY_EDITOR || DEVELOPMENT_BUILD)
namespace WallstopStudios.DxCommandTerminal.Tests.Runtime
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using UI;
    using UnityEngine;
    using UnityEngine.Accessibility;
    using UnityEngine.UIElements;

    /// <summary>Attach only to the terminal in a disposable device project.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TerminalUI), typeof(UIDocument))]
    public sealed class TerminalReaderTrial : MonoBehaviour
    {
        private TerminalUI _terminal;
        private UIDocument _document;
        private ReaderHierarchy _reader;
        private double _nextRefresh;

        private void OnEnable()
        {
            _terminal = GetComponent<TerminalUI>();
            _document = GetComponent<UIDocument>();
        }

        private void LateUpdate()
        {
            if (
                !AssistiveSupport.isScreenReaderEnabled
                || _terminal == null
                || !_terminal.isActiveAndEnabled
                || _terminal.IsClosed
                || _document == null
                || !_document.isActiveAndEnabled
            )
            {
                Release();
                return;
            }
            AccessibilityHierarchy active = AssistiveSupport.activeHierarchy;
            if (active != null && (_reader == null || !ReferenceEquals(active, _reader.Hierarchy)))
            {
                Release();
                return;
            }
            VisualElement root = _document.rootVisualElement;
            if (root?.panel == null)
            {
                Release();
                return;
            }
            if (Time.unscaledTimeAsDouble < _nextRefresh)
            {
                return;
            }
            _nextRefresh = Time.unscaledTimeAsDouble + 0.2;
            _reader ??= new ReaderHierarchy();
            _reader.Refresh(root, Terminal.Buffer);
            if (active == null && _reader.Hierarchy.rootNodes.Count != 0)
            {
                AssistiveSupport.activeHierarchy = _reader.Hierarchy;
            }
        }

        private void OnDisable()
        {
            Release();
        }

        private void Release()
        {
            if (_reader == null)
            {
                return;
            }
            if (ReferenceEquals(AssistiveSupport.activeHierarchy, _reader.Hierarchy))
            {
                AssistiveSupport.activeHierarchy = null;
            }
            _reader = null;
            _nextRefresh = 0;
        }
    }

    internal sealed class ReaderHierarchy
    {
        private const string CardPrefix = "ActionCard-";

        internal AccessibilityHierarchy Hierarchy { get; } = new();
        private readonly List<Button> _buttons = new();
        private readonly List<VisualElement> _visible = new();
        private readonly List<VisualElement> _bound = new();
        private LogItem[] _snapshot = Array.Empty<LogItem>();
        private CommandLog _source;
        private long _version;
        private string _error;

        private static string RunLabel(VisualElement control)
        {
            for (VisualElement parent = control.parent; parent != null; parent = parent.parent)
            {
                if (parent.name != null && parent.name.StartsWith(CardPrefix, StringComparison.Ordinal))
                {
                    return "Run " + parent.name.Substring(CardPrefix.Length);
                }
            }
            throw new InvalidOperationException("The Run button has no command card.");
        }

        private static Rect Frame(VisualElement control)
        {
            if (control.panel == null)
            {
                return Rect.zero;
            }
            Rect bounds = control.worldBound;
            for (VisualElement current = control; current != null; current = current.parent)
            {
                IResolvedStyle style = current.resolvedStyle;
                if (style.display == DisplayStyle.None || style.visibility == Visibility.Hidden || style.opacity <= 0f)
                {
                    return Rect.zero;
                }
                if (current is ScrollView || current.parent == null || current.style.overflow.value == Overflow.Hidden)
                {
                    Rect clip = current is ScrollView scroll ? scroll.contentViewport.worldBound : current.worldBound;
                    bounds = Rect.MinMaxRect(
                        Mathf.Max(bounds.xMin, clip.xMin),
                        Mathf.Max(bounds.yMin, clip.yMin),
                        Mathf.Min(bounds.xMax, clip.xMax),
                        Mathf.Min(bounds.yMax, clip.yMax)
                    );
                }
            }
            if (!(0f < bounds.width && 0f < bounds.height))
            {
                return Rect.zero;
            }
            float scale = control.panel.scaledPixelsPerPoint;
            return new Rect(bounds.position * scale, bounds.size * scale);
        }

        internal void Refresh(VisualElement root, CommandLog buffer)
        {
            ReadError(buffer);
            _visible.Clear();
            if (_error != null)
            {
                Include(root.Q<Button>("LogErrors"));
            }
            Include(root.Q<TextField>("CommandInput"));
            _buttons.Clear();
            root.Query<Button>("ActionRunButton").ToList(_buttons);
            foreach (Button button in _buttons)
            {
                Include(button);
            }

            if (!SameTargets())
            {
                Hierarchy.Clear();
                _bound.Clear();
                foreach (VisualElement element in _visible)
                {
                    _bound.Add(element);
                    Bind(element);
                }
            }

            for (int i = 0; i < _bound.Count; ++i)
            {
                VisualElement element = _bound[i];
                AccessibilityNode node = Hierarchy.rootNodes[i];
                node.frame = Frame(element);
                node.state = element.enabledInHierarchy ? AccessibilityState.None : AccessibilityState.Disabled;
                if (element is TextField input)
                {
                    node.value = input.value;
                }
                else if (node.role == AccessibilityRole.StaticText)
                {
                    node.value = _error;
                }
            }
        }

        internal bool Activate(AccessibilityNode target)
        {
            for (int i = 0; i < _bound.Count; ++i)
            {
                if (!ReferenceEquals(Hierarchy.rootNodes[i], target))
                {
                    continue;
                }
                VisualElement control = _bound[i];
                if (!control.enabledInHierarchy || Frame(control).width <= 0f)
                {
                    return false;
                }
                if (control is TextField input)
                {
                    input.Focus();
                    return true;
                }
                if (target.role != AccessibilityRole.Button)
                {
                    return false;
                }
                using (NavigationSubmitEvent submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = control;
                    control.SendEvent(submit);
                }
                return true;
            }
            return false;
        }

        private void ReadError(CommandLog buffer)
        {
            long version = buffer.Version;
            if (ReferenceEquals(buffer, _source) && _version == version)
            {
                return;
            }
            _source = buffer;
            _version = version;
            _error = null;
            int capacity = buffer.Capacity;
            if (_snapshot.Length < capacity)
            {
                _snapshot = new LogItem[capacity];
            }
            int count = buffer.CopyTo(_snapshot);
            for (int i = count - 1; 0 <= i; --i)
            {
                LogItem item = _snapshot[i];
                if (item.type is TerminalLogType.Error or TerminalLogType.Exception or TerminalLogType.Assert)
                {
                    _error = item.message;
                    break;
                }
            }
            Array.Clear(_snapshot, 0, count);
        }

        private void Include(VisualElement control)
        {
            if (control != null && 0f < Frame(control).width)
            {
                _visible.Add(control);
            }
        }

        private bool SameTargets()
        {
            if (_visible.Count != _bound.Count)
            {
                return false;
            }
            for (int i = 0; i < _bound.Count; ++i)
            {
                if (!ReferenceEquals(_bound[i], _visible[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private void Bind(VisualElement control)
        {
            if (string.Equals(control.name, "LogErrors", StringComparison.Ordinal))
            {
                Hierarchy.AddNode("Newest error").role = AccessibilityRole.StaticText;
                return;
            }
            bool input = control is TextField;
            AccessibilityNode node = Hierarchy.AddNode(input ? "Command input" : RunLabel(control));
#if UNITY_6000_3_OR_NEWER
            node.role = input ? AccessibilityRole.TextField : AccessibilityRole.Button;
            node.invoked += Invoke;
#else
            node.role = AccessibilityRole.Button;
            node.selected += Invoke;
#endif

            bool Invoke()
            {
                return Activate(node);
            }
        }
    }
}
#endif
